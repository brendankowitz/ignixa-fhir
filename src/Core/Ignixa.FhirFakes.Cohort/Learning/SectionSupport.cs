// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// Counts the records a section learned from and the distinct patients they belong to (<see cref="PatientKeys"/>), and
/// writes them as the section's <c>support</c> record. Memory grows with distinct patients (one hash each), never with
/// records. Not thread-safe.
/// </summary>
internal sealed class SectionSupport
{
    public const string SupportProperty = "support";
    public const string PatientsProperty = "patients";
    public const string RecordsProperty = "records";
    public const string SuppressedCellsProperty = "suppressedCells";

    private readonly HashSet<ulong> _patients = [];

    /// <summary>The records counted.</summary>
    public long Records { get; private set; }

    /// <summary>The distinct patients the counted records belong to.</summary>
    public int Patients => _patients.Count;

    /// <summary>Counts <paramref name="resource"/>, and its patient when it has one.</summary>
    public void Count(JsonElement resource) => Count(PatientKeys.TryGet(resource, out ulong patient) ? patient : null);

    /// <summary>Counts a record of <paramref name="patient"/> (a <see cref="PatientKeys"/> key), or of no patient.</summary>
    public void Count(ulong? patient)
    {
        Records++;
        if (patient is { } key)
        {
            _patients.Add(key);
        }
    }

    /// <summary>
    /// Writes <c>modelOut.support[section] = {patients, records, suppressedCells}</c>, creating <c>support</c> if absent.
    /// </summary>
    public void Write(JsonObject modelOut, string section, long suppressedCells)
    {
        ArgumentNullException.ThrowIfNull(modelOut);
        ArgumentException.ThrowIfNullOrEmpty(section);
        ArgumentOutOfRangeException.ThrowIfNegative(suppressedCells);
        if (modelOut[SupportProperty] is not JsonObject support)
        {
            support = [];
            modelOut[SupportProperty] = support;
        }

        support[section] = new JsonObject
        {
            [PatientsProperty] = Patients,
            [RecordsProperty] = Records,
            [SuppressedCellsProperty] = suppressedCells,
        };
    }
}
