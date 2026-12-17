// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;

namespace Ignixa.FhirFakes.Cohort.Tests.Support;

/// <summary>
/// An <see cref="IBufferWriter{T}"/> whose <see cref="GetSpan"/> returns exactly the requested size
/// (at least one byte), so an emitter that writes past its requested size fails instead of landing
/// in the slack a growing buffer would give it.
/// </summary>
internal sealed class ExactSizeBufferWriter : IBufferWriter<byte>
{
    private readonly List<byte> _written = [];
    private byte[] _pending = [];

    public byte[] WrittenBytes => [.. _written];

    public Memory<byte> GetMemory(int sizeHint = 0)
    {
        _pending = new byte[Math.Max(sizeHint, 1)];
        return _pending;
    }

    public Span<byte> GetSpan(int sizeHint = 0) => GetMemory(sizeHint).Span;

    public void Advance(int count)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, _pending.Length);
        _written.AddRange(_pending.AsSpan(0, count));
        _pending = [];
    }
}
