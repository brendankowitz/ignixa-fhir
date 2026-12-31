// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

#nullable enable

using Ignixa.Abstractions;

namespace Ignixa.Application.Tests.Search.Indexing;

/// <summary>
/// An <see cref="IElement"/> adapter that behaves like <paramref name="inner"/> until <paramref name="failingChild"/>
/// is read, then throws <paramref name="failure"/>, so a test controls exactly which exception navigation raises.
/// When <paramref name="referenceTypeName"/> is set, <c>Reference</c> elements report it instead, as an adapter may
/// report the alternate <c>ResourceReference</c> name.
/// </summary>
internal sealed class FailingChildElement(IElement inner, string failingChild, Exception failure, string? referenceTypeName = null) : IElement
{
    public string Name => inner.Name;

    public object? Value => inner.Value;

    public string InstanceType => referenceTypeName is not null && inner.InstanceType == "Reference" ? referenceTypeName : inner.InstanceType;

    public string Location => inner.Location;

    public IType? Type => inner.Type;

    public bool HasPrimitiveValue => inner.HasPrimitiveValue;

    public T? Meta<T>()
        where T : class => inner.Meta<T>();

    public IReadOnlyList<IElement> Children(string? name = null) => name == failingChild
        ? throw failure
        : [.. inner.Children(name).Select(child => new FailingChildElement(child, failingChild, failure, referenceTypeName))];
}
