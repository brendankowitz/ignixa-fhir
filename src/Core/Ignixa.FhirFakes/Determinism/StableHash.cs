// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace Ignixa.FhirFakes.Determinism;

/// <summary>
/// Platform-independent hashing built on the SplitMix64 finalizer. Every value is frozen: generated
/// ids and random draws derive from these functions, so any change to their output changes generated
/// output and is a breaking change.
/// </summary>
/// <remarks>
/// Input is read as little-endian 8-byte lanes on every platform; a final partial lane is
/// zero-padded and the input length is folded into the finalization, so inputs that differ only by
/// trailing zero bytes hash differently. Byte spans hash without allocating; the string overloads
/// encode into stack storage or, for long strings, a buffer rented from <see cref="ArrayPool{T}.Shared"/>.
/// This is not a cryptographic hash.
/// </remarks>
public static class StableHash
{
    private const ulong Lane1Init = 0x243F6A8885A308D3UL;
    private const ulong Lane2Init = 0x13198A2E03707344UL;
    private const ulong LengthMultiplier = 0x9E3779B97F4A7C15UL;
    private const int StackUtf8Limit = 512;

    /// <summary>
    /// The SplitMix64 finalizer: a bijective 64-bit mixer with full avalanche.
    /// </summary>
    public static ulong Mix(ulong z)
    {
        unchecked
        {
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
    }

    /// <summary>
    /// Hashes <paramref name="data"/> to 128 bits under <paramref name="seed"/>.
    /// </summary>
    public static UInt128 Hash128(ReadOnlySpan<byte> data, ulong seed)
    {
        unchecked
        {
            ulong h1 = Mix(seed ^ Lane1Init);
            ulong h2 = Mix(seed ^ Lane2Init);
            ulong length = (ulong)data.Length;

            while (data.Length >= sizeof(ulong))
            {
                Absorb(ref h1, ref h2, BinaryPrimitives.ReadUInt64LittleEndian(data));
                data = data[sizeof(ulong)..];
            }

            if (!data.IsEmpty)
            {
                Span<byte> tail = stackalloc byte[sizeof(ulong)];
                tail.Clear();
                data.CopyTo(tail);
                Absorb(ref h1, ref h2, BinaryPrimitives.ReadUInt64LittleEndian(tail));
            }

            h1 = Mix(h1 ^ length);
            h2 = Mix(h2 ^ (length * LengthMultiplier));
            h1 += h2;
            h2 = Mix(h2 + h1);
            h1 = Mix(h1);
            return new UInt128(h2, h1);
        }
    }

    /// <summary>
    /// Hashes <paramref name="data"/> to 64 bits under <paramref name="seed"/>: the low half of
    /// <see cref="Hash128(ReadOnlySpan{byte}, ulong)"/>.
    /// </summary>
    public static ulong Hash64(ReadOnlySpan<byte> data, ulong seed) => (ulong)Hash128(data, seed);

    /// <summary>
    /// Hashes the UTF-8 encoding of <paramref name="utf16"/>; equal to
    /// <see cref="Hash64(ReadOnlySpan{byte}, ulong)"/> over those bytes. Lone surrogates encode as
    /// U+FFFD, as <see cref="Encoding.UTF8"/> does.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="utf16"/> is null.</exception>
    public static ulong Hash64(string utf16, ulong seed) => (ulong)Hash128(utf16, seed);

    /// <summary>
    /// Hashes the UTF-8 encoding of <paramref name="utf16"/> to 128 bits: short strings encode into
    /// stack storage, longer ones into a buffer rented from <see cref="ArrayPool{T}.Shared"/>. Lone
    /// surrogates encode as U+FFFD, as <see cref="Encoding.UTF8"/> does.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="utf16"/> is null.</exception>
    public static UInt128 Hash128(string utf16, ulong seed)
    {
        ArgumentNullException.ThrowIfNull(utf16);

        int maxBytes = Encoding.UTF8.GetMaxByteCount(utf16.Length);
        if (maxBytes <= StackUtf8Limit)
        {
            Span<byte> buffer = stackalloc byte[StackUtf8Limit];
            int written = Encoding.UTF8.GetBytes(utf16, buffer);
            return Hash128(buffer[..written], seed);
        }

        byte[] rented = ArrayPool<byte>.Shared.Rent(maxBytes);
        try
        {
            int written = Encoding.UTF8.GetBytes(utf16, rented);
            return Hash128(rented.AsSpan(0, written), seed);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static void Absorb(ref ulong h1, ref ulong h2, ulong lane)
    {
        unchecked
        {
            h1 = Mix(h1 ^ lane) + h2;
            h2 = Mix(h2 ^ BitOperations.RotateLeft(lane, 29)) + h1;
        }
    }
}
