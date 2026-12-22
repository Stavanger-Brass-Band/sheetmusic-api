using System;

namespace SheetMusic.Api.Configuration;

/// <summary>
/// Documents an action's 200 response as binary content of one of the given content types. Unlike
/// <c>[Produces]</c> it does not affect content negotiation, so error responses are unchanged.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ProducesFileAttribute(params string[] contentTypes) : Attribute
{
    public string[] ContentTypes { get; } = contentTypes;
}
