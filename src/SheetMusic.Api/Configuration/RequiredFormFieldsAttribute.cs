using System;

namespace SheetMusic.Api.Configuration;

/// <summary>
/// Marks multipart form fields of an action as required in the OpenAPI document. For actions that read the multipart
/// body themselves, and so have no documented request body, the fields are documented as files. No runtime effect.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class RequiredFormFieldsAttribute(params string[] fields) : Attribute
{
    public string[] Fields { get; } = fields;
}
