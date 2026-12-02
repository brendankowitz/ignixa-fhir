// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;

namespace Ignixa.FhirFakes.Cohort.Tests.Support;

/// <summary>Writes one row with an emitter, as the emitters' <c>Write(in values, output)</c> methods do.</summary>
internal delegate void EmitRow<T>(in T row, IBufferWriter<byte> output);
