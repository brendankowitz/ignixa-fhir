// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cli.Tests;

/// <summary>
/// Redirects the process-global <see cref="Console.Out"/> and <see cref="Console.Error"/> until disposed. Use it only in
/// tests in <see cref="CliExitCodeGroup"/>, which never run in parallel with each other.
/// </summary>
internal sealed class ConsoleCapture : IDisposable
{
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "The original console writer belongs to the process and is restored, not disposed.")]
    private readonly TextWriter _originalOut = Console.Out;

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "The original console writer belongs to the process and is restored, not disposed.")]
    private readonly TextWriter _originalError = Console.Error;
    private readonly StringWriter _out = new();
    private readonly StringWriter _error = new();

    public ConsoleCapture()
    {
        Console.SetOut(_out);
        Console.SetError(_error);
    }

    public string Out => _out.ToString();

    public string Error => _error.ToString();

    /// <summary>Restores the original writers. The captured text stays readable afterwards.</summary>
    public void Dispose()
    {
        Console.SetOut(_originalOut);
        Console.SetError(_originalError);
        _out.Dispose();
        _error.Dispose();
    }
}
