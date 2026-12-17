// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using System.Text;
using System.Text.Json;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Support;

/// <summary>The shared steps of the emitter tests: NDJSON of rows, parsing it back, and the exact-size buffer check.</summary>
internal static class EmitterGoldens
{
    public static string Path(string name) =>
        System.IO.Path.Combine(RepoRoot.Find(), "test", "Ignixa.FhirFakes.Cohort.Tests", "Goldens", name);

    /// <summary>Emits every row followed by a newline.</summary>
    public static byte[] Ndjson<T>(IEnumerable<T> rows, EmitRow<T> emit)
    {
        var output = new ArrayBufferWriter<byte>();
        foreach (T row in rows)
        {
            emit(in row, output);
            output.Write("\n"u8);
        }

        return output.WrittenSpan.ToArray();
    }

    public static IEnumerable<string> Lines(byte[] ndjson) =>
        Encoding.UTF8.GetString(ndjson).Split('\n', StringSplitOptions.RemoveEmptyEntries);

    public static string[] KeysOf(string line) => [.. ParseRoot(line).EnumerateObject().Select(p => p.Name)];

    public static JsonElement ParseRoot(string line)
    {
        using JsonDocument document = JsonDocument.Parse(line);
        return document.RootElement.Clone();
    }

    /// <summary>
    /// Asserts each row emits the same bytes into a buffer of exactly the requested size as into a growing one, so the
    /// emitter never writes past the span it asked for.
    /// </summary>
    public static void AssertExactSize<T>(IEnumerable<T> rows, EmitRow<T> emit)
    {
        foreach (T row in rows)
        {
            var exact = new ExactSizeBufferWriter();
            var growing = new ArrayBufferWriter<byte>();
            emit(in row, exact);
            emit(in row, growing);
            exact.WrittenBytes.ShouldBe(growing.WrittenSpan.ToArray());
        }
    }
}
