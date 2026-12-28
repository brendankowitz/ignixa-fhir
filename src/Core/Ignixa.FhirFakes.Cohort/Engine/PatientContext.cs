// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using System.Globalization;
using Ignixa.FhirFakes.Cohort.Messiness;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.DataQuality;
using Ignixa.FhirFakes.Determinism;

namespace Ignixa.FhirFakes.Cohort.Engine;

/// <summary>
/// Everything a provider knows about the patient being generated, plus the engine's scratch buffer
/// that emitters write into. One instance per <see cref="CohortEngine.GeneratePatient"/> call.
/// </summary>
/// <remarks>
/// <para>
/// Key layout, shared by every provider: a provider's fixed scopes are small constants (below 2^63);
/// <see cref="NamedScope"/> sets the top bit, so a fixed scope and a named scope never coincide. Two names
/// could in principle hash to the same scope (probability about 2^-63 per pair), which is accepted.
/// Per-stay draws use <see cref="Slot"/>, which packs the stay ordinal and an index within the stay.
/// </para>
/// <para>
/// Emitters write one resource into <see cref="Output"/>; <see cref="Commit"/> hands its bytes to the
/// resource writer and empties the buffer, so the buffer never holds more than one resource. Faults injected into the
/// resource wait in the same way and reach the ledger only after the writer has taken the resource.
/// </para>
/// </remarks>
internal sealed class PatientContext
{
    private const ulong NamedScopeBit = 1UL << 63;

    // Separates named-scope hashes from every other StableHash use.
    private const ulong NamedScopeSeed = 0x636F686F7274736EUL;

    private readonly ArrayBufferWriter<byte> _buffer;
    private readonly long _recordNumber;
    private readonly MessinessContext? _messiness;
    private readonly IFaultLedger? _ledger;

    // The faults of the resource being emitted; null without a ledger, when nothing is recorded.
    private readonly PendingFaults? _pending;

    /// <param name="messiness">The run's fault decisions; null injects no fault.</param>
    /// <param name="ledger">
    /// Receives the faults of each resource right after the resource is handed to its writer (see <see cref="Commit"/>), so a
    /// ledger that is also the writer can tell whether it kept the resource; null records none.
    /// </param>
    public PatientContext(
        ulong seed,
        long patientIndex,
        string patientId,
        EffectiveModel model,
        PatientSkeleton skeleton,
        ArrayBufferWriter<byte> buffer,
        MessinessContext? messiness = null,
        IFaultLedger? ledger = null)
    {
        Seed = seed;
        PatientIndex = patientIndex;
        PatientId = patientId;
        _recordNumber = BusinessIdentifiers.MedicalRecordNumber(seed, patientIndex);
        MedicalRecordNumber = _recordNumber.ToString(CultureInfo.InvariantCulture);
        Model = model;
        Skeleton = skeleton;
        _buffer = buffer;
        _messiness = messiness;
        _ledger = ledger;
        _pending = ledger is null ? null : new PendingFaults();
    }

    public ulong Seed { get; }

    public long PatientIndex { get; }

    /// <summary>The id of the patient's Patient resource; every patient-scoped resource references it.</summary>
    public string PatientId { get; }

    /// <summary>
    /// The patient's medical record number: the Patient's identifier value and the prefix of every other identifier value
    /// of the patient's resources.
    /// </summary>
    public string MedicalRecordNumber { get; }

    public EffectiveModel Model { get; }

    public PatientSkeleton Skeleton { get; }

    /// <summary>The scratch buffer the next resource is written into; always empty between resources.</summary>
    public IBufferWriter<byte> Output => _buffer;

    /// <summary>Returns a scope for <paramref name="name"/> (for example an item code) that is disjoint from fixed scopes.</summary>
    public static ulong NamedScope(string name) => StableHash.Hash64(name, NamedScopeSeed) | NamedScopeBit;

    /// <summary>Packs a stay ordinal and an index within the stay (a draw, an event) into one slot.</summary>
    public static ulong Slot(int stayOrdinal, int index) => ((ulong)(uint)stayOrdinal << 32) | (uint)index;

    public DrawKey Key(int providerId, ulong scope, ulong slot) => new(Seed, PatientIndex, providerId, scope, slot);

    /// <summary>The uniform draw in [0, 1) addressed by <see cref="Key"/>.</summary>
    public double Uniform(int providerId, ulong scope, ulong slot) => KeyedRandom.Uniform(Key(providerId, scope, slot));

    /// <summary>Derives the id of this patient's resource of <paramref name="kind"/> named by <paramref name="localKey"/>.</summary>
    public string Id(ResourceKind kind, string localKey) => ResourceIds.Derive(Seed, kind, PatientIndex, localKey);

    /// <summary>
    /// The fault-decision key of this patient's resource of <paramref name="kind"/> named by <paramref name="localKey"/> (the
    /// local key passed to <see cref="Id"/>); see <see cref="MessinessContext.ResourceKey"/>.
    /// </summary>
    public ulong ResourceKey(ResourceKind kind, string localKey) => MessinessContext.ResourceKey(kind, PatientIndex, localKey);

    /// <summary>
    /// The fault decisions of this patient's resource of <paramref name="kind"/> named by <paramref name="localKey"/>, with
    /// id <paramref name="resourceId"/>. Faults draw from their own hash domain, never from <see cref="Uniform"/>, so
    /// deciding them shifts no provider draw. When the kind is unrated (or messiness is off) no key is hashed.
    /// </summary>
    public ResourceFaults Faults(ResourceKind kind, string localKey, string resourceId) =>
        _messiness is { } messiness && messiness.Rates(kind)
            ? new ResourceFaults(messiness, _pending, kind, ResourceKey(kind, localKey), resourceId)
            : default;

    /// <summary>
    /// The business identifier value of this patient's resource of <paramref name="kind"/>: the medical record number, the
    /// kind and the resource's local-key tuple <paramref name="fields"/> (and catalog code <paramref name="tail"/>), as
    /// <see cref="BusinessIdentifiers.Format"/> lays them out. Unique per (patient, identifier system) by construction
    /// whenever the tuple is the one the resource's id is keyed by; it makes no random draw, so it never shifts one. The
    /// copies an <see cref="FaultKind.ExactDuplicate"/> or <see cref="FaultKind.DuplicateIdentifier"/> fault adds reuse their
    /// original's identifier on purpose: a shared identifier is the fault.
    /// </summary>
    /// <exception cref="ArgumentException">The tuple does not have <paramref name="kind"/>'s shape.</exception>
    public string Identifier(ResourceKind kind, ReadOnlySpan<int> fields, string? tail = null) =>
        BusinessIdentifiers.Format(_recordNumber, kind, fields, tail);

    /// <summary>
    /// Writes the resource in <see cref="Output"/> as <paramref name="kind"/>, empties the buffer, then records the faults
    /// injected since the previous commit (the resource's own, and those of a copy it is) to the ledger.
    /// </summary>
    public void Commit(ResourceKind kind, IResourceWriter writer)
    {
        writer.Write(kind, _buffer.WrittenSpan);
        _buffer.ResetWrittenCount();
        _pending?.FlushTo(_ledger!);
    }
}
