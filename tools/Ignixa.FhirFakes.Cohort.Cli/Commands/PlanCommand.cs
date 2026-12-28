// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.CommandLine;
using System.Globalization;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Operations;

namespace Ignixa.FhirFakes.Cohort.Cli.Commands;

/// <summary>
/// The <c>plan</c> verb: sizes a run by generating its first patients in process, prints the estimate and optionally
/// writes the <c>plan.json</c> that <c>run --plan</c> verifies and executes shard by shard.
/// </summary>
/// <remarks>
/// Every printed figure is a pure function of the arguments and the model except the measured-throughput line:
/// compute estimates use <c>--mbps-per-core</c>, never this machine's timing, so a plan prints the same everywhere.
/// </remarks>
internal static class PlanCommand
{
    private const string RawBasis = PlanRequest.RawBasis;
    private const string CompressedBasis = PlanRequest.CompressedBasis;

    /// <summary>
    /// The printed <c>--max-bytes</c> exceeds a shard's expected bytes by this factor, because shards are sized by the
    /// average patient and a shard of heavier-than-average patients must not stop at its cap.
    /// </summary>
    private const decimal MaxBytesHeadroom = 1.25m;

    private static readonly string[] SiUnits = ["B", "KB", "MB", "GB", "TB", "PB", "EB"];

    public static Command Create()
    {
        var patientsOption = new Option<long?>("--patients") { Description = "Patients in the run; excludes --target-size" };
        var targetSizeOption = new Option<string?>("--target-size")
        {
            Description = "Fill this size (for example 1PB) with whole patients, in --size-basis bytes; excludes --patients",
        };
        var sizeBasisOption = new Option<string>("--size-basis")
        {
            Description = $"What --target-size counts: '{RawBasis}' uncompressed NDJSON bytes, or '{CompressedBasis}' gzip bytes (converted with --compression-ratio)",
            DefaultValueFactory = _ => RawBasis,
        };
        sizeBasisOption.AcceptOnlyFromAmong(RawBasis, CompressedBasis);
        var compressionRatioOption = new Option<double>("--compression-ratio") { Description = "Raw bytes per gzip byte", DefaultValueFactory = _ => 16 };
        var shardSizeOption = new Option<string>("--shard-size") { Description = "Uncompressed bytes per shard to aim for", DefaultValueFactory = _ => "64GB" };
        var partSizeOption = new Option<string>("--part-size") { Description = "The run's --part-size, for the object count", DefaultValueFactory = _ => "256MB" };
        var coresOption = new Option<int?>("--cores") { Description = "Estimate wall clock on this many cores; excludes --deadline" };
        var deadlineOption = new Option<double?>("--deadline") { Description = "Estimate the cores needed to finish within this many hours; excludes --cores" };
        var mbpsOption = new Option<double>("--mbps-per-core")
        {
            Description = "Assumed generation throughput per core, in MB (10^6 bytes) per second; this machine's measured rate is printed but not used",
            DefaultValueFactory = _ => 20,
        };
        var calibrationOption = new Option<int>("--calibration-patients") { Description = "Patients to generate in process to measure the model", DefaultValueFactory = _ => 2_000 };
        var modelLayers = new ModelLayerOptions(overlays: true);
        var seedOption = new Option<ulong>("--seed") { Description = "Run seed, recorded in the plan", DefaultValueFactory = _ => 42 };
        var outOption = new Option<FileInfo?>("--out") { Description = "Write the plan (for 'run --plan') to this file" };

        var command = new Command("plan", "Estimate a cohort run's size, shards and compute, and optionally write its plan.json");
        command.Options.Add(patientsOption);
        command.Options.Add(targetSizeOption);
        command.Options.Add(sizeBasisOption);
        command.Options.Add(compressionRatioOption);
        command.Options.Add(shardSizeOption);
        command.Options.Add(partSizeOption);
        command.Options.Add(coresOption);
        command.Options.Add(deadlineOption);
        command.Options.Add(mbpsOption);
        command.Options.Add(calibrationOption);
        modelLayers.AddTo(command);
        command.Options.Add(seedOption);
        command.Options.Add(outOption);

        command.SetAction(async (parseResult, cancellationToken) =>
        {
            TextWriter output = parseResult.InvocationConfiguration.Output;
            TextWriter error = parseResult.InvocationConfiguration.Error;
            try
            {
                // Hands control back first: Ctrl+C is handled only once this action has returned its task, and what follows can
                // run for minutes without awaiting anything incomplete.
                await Task.Yield();
                PlanRequest request = CreateRequest(
                    parseResult.GetValue(patientsOption),
                    parseResult.GetValue(targetSizeOption),
                    parseResult.GetValue(sizeBasisOption)!,
                    parseResult.GetValue(compressionRatioOption),
                    parseResult.GetValue(shardSizeOption)!,
                    parseResult.GetValue(partSizeOption)!,
                    parseResult.GetValue(coresOption),
                    parseResult.GetValue(deadlineOption),
                    parseResult.GetValue(mbpsOption));
                int calibrationPatients = parseResult.GetValue(calibrationOption);
                if (calibrationPatients < 1)
                {
                    throw new CommandFailedException(ExitCodes.Error, $"--calibration-patients must be positive (got {calibrationPatients}).");
                }

                ulong seed = parseResult.GetValue(seedOption);
                OverlaySelector model = await modelLayers.LoadRunAsync(parseResult, cancellationToken);
                CalibrationResult calibration = CalibrationRun.Measure(ModelFiles.CreateEngine(model, seed), calibrationPatients, cancellationToken);
                PlanEstimate estimate = Estimate(calibration, request);
                await PrintAsync(output, calibration, request, estimate);

                if (parseResult.GetValue(outOption) is { } planFile)
                {
                    var plan = new RunPlan(
                        estimate.Patients,
                        estimate.Shards,
                        seed,
                        model.Hash,
                        CohortInfo.EngineVersion,
                        CohortInfo.FlavorName,
                        model.Base.Merged,
                        request.ShardBytes)
                    {
                        Overlays = [.. model.Overlays.Select(overlay => overlay.Document)],
                        OverlayTail = model.Overlays.Count > 0 ? model.Tail?.Patch : null,
                    };
                    await AtomicFile.WriteAsync(planFile, RunPlanJson.Serialize(plan), "plan", cancellationToken);
                    (long shardPatients, decimal shardMaxBytes) = ShardCaps(calibration, plan);
                    await output.WriteLineAsync(Format(
                        $"Plan written to {planFile.FullName}; run each shard with: run --plan <plan> --shard i --out <run> --max-patients {shardPatients} --max-bytes {ByteSizeArgument(shardMaxBytes)}"));
                }

                return ExitCodes.Ok;
            }
            catch (CommandFailedException failure)
            {
                await error.WriteLineAsync(failure.Message);
                return failure.ExitCode;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                await error.WriteLineAsync("plan was cancelled; no plan was written.");
                return ExitCodes.Error;
            }
        });

        return command;
    }

    /// <exception cref="CommandFailedException">An argument is malformed, out of range or conflicts with another.</exception>
    private static PlanRequest CreateRequest(
        long? patients,
        string? targetSize,
        string sizeBasis,
        double compressionRatio,
        string shardSize,
        string partSize,
        int? cores,
        double? deadlineHours,
        double megabytesPerSecondPerCore)
    {
        try
        {
            return new PlanRequest(
                patients,
                targetSize is null ? null : ByteSize.Parse(targetSize),
                sizeBasis,
                compressionRatio,
                ByteSize.Parse(shardSize),
                cores,
                deadlineHours is { } hours ? TimeSpan.FromHours(hours) : null,
                megabytesPerSecondPerCore,
                ByteSize.Parse(partSize));
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException or OverflowException)
        {
            throw new CommandFailedException(
                ExitCodes.Error,
                $"Invalid plan arguments (give exactly one of --patients and --target-size, at most one of --cores and --deadline, and positive sizes and rates): {exception.Message}");
        }
    }

    /// <exception cref="CommandFailedException">The run cannot be sized, or its target size does not fit one patient.</exception>
    private static PlanEstimate Estimate(CalibrationResult calibration, PlanRequest request)
    {
        PlanEstimate estimate;
        try
        {
            estimate = PlanCalculator.Estimate(calibration, request);
        }
        catch (Exception exception) when (exception is InvalidOperationException or OverflowException)
        {
            throw new CommandFailedException(ExitCodes.Error, $"Cannot size this run: {exception.Message}");
        }

        if (request.TargetBytes is { } target && estimate.Patients == 0)
        {
            long patientBytes = calibration.ByKind.Values.Sum(totals => totals.Bytes) / calibration.Patients;
            throw new CommandFailedException(
                ExitCodes.Error,
                $"--target-size of {HumanBytes(target)} is smaller than one patient, which averages {HumanBytes(patientBytes)} of raw NDJSON plus its share of facility data. Give a larger size, or --patients.");
        }

        return estimate;
    }

    private static async Task PrintAsync(TextWriter output, CalibrationResult calibration, PlanRequest request, PlanEstimate estimate)
    {
        long calibrationBytes = calibration.ByKind.Values.Sum(totals => totals.Bytes);
        long calibrationResources = calibration.ByKind.Values.Sum(totals => totals.Resources);
        long facilityBytes = calibration.FacilityByKind.Values.Sum(totals => totals.Bytes);
        long facilityResources = calibration.FacilityByKind.Values.Sum(totals => totals.Resources);
        string measured = calibration.Elapsed > TimeSpan.Zero
            ? Format($"{(calibrationBytes + facilityBytes) / 1_000_000d / calibration.Elapsed.TotalSeconds:N1} MB/s")
            : "too fast to time";

        await output.WriteLineAsync(Format(
            $"Calibrated on {calibration.Patients:N0} patients: {calibrationResources:N0} resources, {calibrationBytes:N0} bytes ({calibrationBytes / calibration.Patients:N0} bytes per patient)."));
        await output.WriteLineAsync(Format(
            $"Each facility of {calibration.PatientsPerFacility:N0} patients adds {facilityResources:N0} reference resources, {facilityBytes:N0} bytes."));
        await output.WriteLineAsync(Format(
            $"Throughput measured on one core of this machine: {measured} (informational; estimates assume --mbps-per-core {request.MegabytesPerSecondPerCore:0.###})."));
        await output.WriteLineAsync(Format($"Patients:   {estimate.Patients:N0}"));
        await output.WriteLineAsync(Format($"Resources:  {estimate.Resources:N0}"));
        await output.WriteLineAsync(Format(
            $"Bytes:      {estimate.Bytes:N0} raw NDJSON ({HumanBytes(estimate.Bytes)}); about {HumanBytes((long)(estimate.Bytes / request.CompressionRatio))} gzip at ratio {request.CompressionRatio:0.##}"));
        await output.WriteLineAsync("By kind (resources, raw bytes):");
        foreach ((string kind, KindTotals totals) in estimate.ByKind)
        {
            if (totals.Resources > 0)
            {
                await output.WriteLineAsync(Format($"  {kind,-38} {totals.Resources,22:N0} {totals.Bytes,26:N0}"));
            }
        }

        await output.WriteLineAsync(Format($"Shards:     {estimate.Shards:N0} of up to {HumanBytes(request.ShardBytes)} raw"));
        await output.WriteLineAsync(Format($"Core-hours: {estimate.CoreHours:N1} at {request.MegabytesPerSecondPerCore:0.###} MB/s per core"));
        if (estimate.WallClock is { } wallClock)
        {
            await output.WriteLineAsync(Format($"Wall clock on {request.Cores:N0} cores: {wallClock.TotalHours:N1} hours"));
        }

        if (estimate.CoresForDeadline is { } cores)
        {
            await output.WriteLineAsync(Format($"Cores for a {request.Deadline!.Value.TotalHours:0.##}-hour deadline: {cores:N0}"));
        }

        await output.WriteLineAsync(Format($"Objects:    {estimate.ObjectCount:N0} (parts plus one manifest per shard)"));
        if (estimate.HeavyTailWarning)
        {
            await output.WriteLineAsync(Format(
                $"Warning: heavy tail. The largest 1% of calibration patients hold {calibration.TopPercentByteShare * 100:0.#}% of its bytes (threshold {PlanCalculator.HeavyTailShareThreshold * 100:0.#}%), so these estimates are less certain; calibrate on more patients with --calibration-patients."));
        }
    }

    /// <summary>
    /// The <c>--max-patients</c> and <c>--max-bytes</c> every shard of <paramref name="plan"/> fits: the largest shard's
    /// patients (shard 0 holds any extra one), and the larger of the shard target and that shard's estimated bytes, with
    /// <see cref="MaxBytesHeadroom"/>. The estimate charges the shard the most facilities a shard of that many patients
    /// can own, each with one facility's reference bytes.
    /// </summary>
    private static (long Patients, decimal MaxBytes) ShardCaps(CalibrationResult calibration, RunPlan plan)
    {
        (long first, long end) = ShardMath.Range(plan.Patients, plan.Shards, 0);
        long patients = end - first;
        decimal calibrationBytes = calibration.ByKind.Values.Sum(totals => totals.Bytes);
        decimal facilityBytes = calibration.FacilityByKind.Values.Sum(totals => totals.Bytes);
        decimal shardEstimate = decimal.Ceiling(patients * calibrationBytes / calibration.Patients)
            + (calibration.FacilityCount(patients) * facilityBytes);
        return (patients, Math.Max(plan.ShardTargetBytes, shardEstimate) * MaxBytesHeadroom);
    }

    /// <summary>SI units (powers of 1000), as <c>--target-size</c> and <c>--shard-size</c> are written.</summary>
    private static string HumanBytes(long bytes)
    {
        (decimal value, string unit) = ScaleToUnit(bytes, SiUnits.Length);
        return Format($"{value:0.##} {unit}");
    }

    /// <summary>
    /// <paramref name="bytes"/> as a <see cref="ByteSize"/> argument (SI unit, no space) rounded up at two decimals, so
    /// a <c>--max-bytes</c> of it never stops a shard below <paramref name="bytes"/>.
    /// </summary>
    private static string ByteSizeArgument(decimal bytes)
    {
        // ByteSize knows no unit above PB.
        (decimal value, string unit) = ScaleToUnit(bytes, Array.IndexOf(SiUnits, "PB") + 1);
        return Format($"{decimal.Ceiling(value * 100) / 100:0.##}{unit}");
    }

    /// <summary>Scales <paramref name="bytes"/> to the largest of the first <paramref name="unitCount"/> SI units in which it rounds below 1000.</summary>
    private static (decimal Value, string Unit) ScaleToUnit(decimal bytes, int unitCount)
    {
        decimal value = bytes;
        int unit = 0;
        // Rounded as printed, so 999.999 TB prints as 1 PB rather than 1000 TB.
        while (decimal.Round(value, 2) >= 1_000 && unit < unitCount - 1)
        {
            value /= 1_000;
            unit++;
        }

        return (value, SiUnits[unit]);
    }

    private static string Format(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
