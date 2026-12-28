// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Model;

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// Collects what every written cell of one section rests on and writes it as
/// <c>support.&lt;section&gt;.cells</c>: <c>{"&lt;cell's model JSONPath&gt;": {patients, records}}</c>, where
/// <c>patients</c> counts the distinct patients the cell was learned from and <c>records</c> its observations (the values
/// of a table, the trials of a share, the picks of a categorical or catalog). Both counts are exact, so a verifier can size
/// sampling error at any sample size; a published layer keeps the patients alone, rounded (<see cref="PublishedSupport"/>).
/// Only written cells are recorded. Support only; it never changes a model section. Not thread-safe.
/// </summary>
internal sealed class CellSupport
{
    /// <summary>The section support property holding the cells.</summary>
    public const string Property = "cells";

    /// <summary>A cell's distinct patients.</summary>
    public const string PatientsProperty = "patients";

    /// <summary>A cell's observations.</summary>
    public const string RecordsProperty = "records";

    private readonly SortedDictionary<string, (long Patients, long Records)> _cells = new(StringComparer.Ordinal);

    /// <summary>The model JSONPath of the cell at <paramref name="names"/> under <paramref name="section"/>.</summary>
    public static string PathOf(string section, params string[] names) =>
        names.Aggregate(ModelPath.Property(ModelPath.Root, section), ModelPath.Property);

    /// <summary>Records the cell written at <paramref name="path"/>; a later record for the same path replaces it.</summary>
    public void Add(string path, long patients, long records)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentOutOfRangeException.ThrowIfNegative(patients);
        ArgumentOutOfRangeException.ThrowIfNegative(records);
        _cells[path] = (patients, records);
    }

    /// <summary>Writes the cells to <c>modelOut.support[section].cells</c>, which <see cref="SectionSupport.Write"/> made.</summary>
    public void Write(JsonObject modelOut, string section)
    {
        ArgumentNullException.ThrowIfNull(modelOut);
        var cells = new JsonObject();
        foreach ((string path, (long patients, long records)) in _cells)
        {
            cells[path] = new JsonObject { [PatientsProperty] = patients, [RecordsProperty] = records };
        }

        modelOut[SectionSupport.SupportProperty]![section]![Property] = cells;
    }
}
