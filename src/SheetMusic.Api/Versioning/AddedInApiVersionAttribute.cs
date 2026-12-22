using System;

namespace SheetMusic.Api.Versioning;

/// <summary>
/// Marks a model property that only exists from the given API version, so earlier OpenAPI documents leave it out.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class AddedInApiVersionAttribute(int majorVersion) : Attribute
{
    public int MajorVersion { get; } = majorVersion;
}
