// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// One line of a corpus, as handed to <see cref="ModelLearner.Observe"/>. The caller reads the files; the learner never does.
/// </summary>
/// <param name="SourceName">The file the line came from (a path or a name). It prefixes every error about the line, and
/// its stem (last path segment without <c>.gz</c> and then <c>.ndjson</c>, <c>.jsonl</c> or <c>.json</c>) is the key
/// for a kind map's <c>byFile</c> entries.</param>
/// <param name="LineNumber">The 1-based line number within <paramref name="SourceName"/>.</param>
/// <param name="Json">The line's raw UTF-8 bytes: one JSON object, without the line terminator. Only read during
/// <see cref="ModelLearner.Observe"/>, so the caller may reuse the buffer afterwards.</param>
public readonly record struct CorpusRecord(string SourceName, long LineNumber, ReadOnlyMemory<byte> Json);
