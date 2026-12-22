using System;

namespace SheetMusic.Api.Configuration;

/// <summary>
/// Marks a request property or action parameter as required in the OpenAPI document. Unlike <c>[Required]</c> or the
/// <c>required</c> modifier it has no runtime effect; only use it where a validator, handler or database constraint
/// already rejects a request without the value.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter)]
public sealed class DocumentedAsRequiredAttribute : Attribute;
