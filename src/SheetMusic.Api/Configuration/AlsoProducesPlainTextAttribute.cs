using System;

namespace SheetMusic.Api.Configuration;

/// <summary>
/// Documents that a response with this status is either the declared type or a plain text message.
/// <c>[ProducesResponseType]</c> can only describe one body per status code.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class AlsoProducesPlainTextAttribute(int statusCode) : Attribute
{
    public int StatusCode { get; } = statusCode;
}
