// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Messiness;
using Ignixa.FhirFakes.DataQuality;

namespace Ignixa.FhirFakes.Cohort.Tests.Messiness;

/// <summary>
/// The share of each kind's resources the shipped default model should show each fault in, as documented in
/// <c>default-model.sources.md</c>: rounded headline aggregates of the reference corpus where it reports one, else the
/// authored placeholder 0.001 pending local measurement. Model rates differ from these only where a fault loses its field
/// to another (unit variants to missing units), so that the observed share, not the rate, is the target.
/// </summary>
internal static class DefaultModelTargets
{
    private const double Placeholder = 0.001;

    private static readonly ResourceKind[] LabAndChart = [ResourceKind.LabObservation, ResourceKind.IcuChartObservation];

    public static IReadOnlyDictionary<(FaultKind Fault, ResourceKind Kind), double> Observed { get; } = Build();

    private static Dictionary<(FaultKind, ResourceKind), double> Build()
    {
        Dictionary<(FaultKind, ResourceKind), double> targets = new()
        {
            [(FaultKind.MissingUnit, ResourceKind.LabObservation)] = 0.058,
            [(FaultKind.MissingUnit, ResourceKind.IcuChartObservation)] = 0.14,
            [(FaultKind.DroppedOptionalLink, ResourceKind.HospitalEncounter)] = 0.15,
            [(FaultKind.ExactDuplicate, ResourceKind.LabObservation)] = 0.0017,
            [(FaultKind.ExactDuplicate, ResourceKind.IcuChartObservation)] = 0.0029,
            [(FaultKind.DuplicateIdentifier, ResourceKind.LabObservation)] = 0.00097,
            [(FaultKind.DuplicateIdentifier, ResourceKind.IcuChartObservation)] = 0.00097,
        };

        // Measured faults only where the evidence names them (lab and chart results); the rest on every catalogued kind.
        foreach (FaultKind fault in (FaultKind[])[FaultKind.UnitVariant, FaultKind.SentinelValue, FaultKind.ImplausibleValue, FaultKind.FloatNoise])
        {
            foreach (ResourceKind kind in LabAndChart)
            {
                targets[(fault, kind)] = Placeholder;
            }
        }

        FaultKind[] everywhere =
        [
            FaultKind.ReducedDatePrecision,
            FaultKind.TrailingWhitespace,
            FaultKind.PlaceholderText,
            FaultKind.FreeTextCode,
            FaultKind.CodeSystemFallback,
            FaultKind.CorrectedStatus,
            FaultKind.BoilerplateNarrative,
        ];
        foreach (FaultKind fault in everywhere)
        {
            foreach (ResourceKind kind in FaultCatalogue.Get(fault).AppliesTo)
            {
                targets[(fault, kind)] = Placeholder;
            }
        }

        return targets;
    }
}
