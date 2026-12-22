using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using SheetMusic.Api.Users.Errors;
using System;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;

namespace SheetMusic.Api.Errors;

public class ErrorHandlerMiddleware(RequestDelegate next, ILogger<ErrorHandlerMiddleware> logger)
{
    // Matches the camelCase naming ASP.NET Core MVC uses by default for controller responses, so
    // manually-serialized error responses (this middleware runs outside the MVC pipeline) look the same.
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    public async Task Invoke(HttpContext context)
    {
        try
        {
            await next.Invoke(context);
        }
        catch (ExceptionBase eb)
        {
            LogHandledError(eb);

            var errorType = eb.GetType().Name;
            var error = new ProblemDetails { Status = (int)eb.StatusCode, Type = errorType, Title = errorType, Detail = eb.Message };

            if (eb.Extensions is not null)
            {
                foreach (var (key, value) in eb.Extensions)
                    error.Extensions[key] = value;
            }

            await WriteProblemDetailsAsync(context, error);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // The caller went away, so there is nobody to answer and nothing has failed.
            logger.LogInformation("Request was cancelled by the caller");

            if (!context.Response.HasStarted)
                context.Response.StatusCode = StatusCodes.Status499ClientClosedRequest;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Unhandled error occured");

            // Never echo the exception details back to the caller - they may contain sensitive information.
            var error = new ProblemDetails
            {
                Status = (int)HttpStatusCode.InternalServerError,
                Type = "InternalServerError",
                Title = "InternalServerError",
                Detail = "An unexpected error occurred while processing the request."
            };

            await WriteProblemDetailsAsync(context, error);
        }
    }

    // Client errors (4xx) are expected outcomes of bad or stale requests, not server faults, so they
    // must not show up as errors in telemetry. 404 is the most common and least interesting of them.
    // 424 (BlobInteractionError) signals a failing storage dependency, so it stays at Error.
    // RoleNotMappedError (409) means the server's role configuration is incomplete, so it is logged at Error too.
    private void LogHandledError(ExceptionBase eb)
    {
        var statusCode = (int)eb.StatusCode;
        var errorType = eb.GetType().Name;

        if (statusCode >= 500 || eb.StatusCode == HttpStatusCode.FailedDependency || eb is RoleNotMappedError)
            logger.LogError(eb, "{ErrorType} ({StatusCode}): {Message}", errorType, statusCode, eb.Message);
        else if (eb.StatusCode == HttpStatusCode.NotFound)
            logger.LogInformation("{ErrorType} ({StatusCode}): {Message}", errorType, statusCode, eb.Message);
        else
            logger.LogWarning("{ErrorType} ({StatusCode}): {Message}", errorType, statusCode, eb.Message);
    }

    private static async Task WriteProblemDetailsAsync(HttpContext context, ProblemDetails error)
    {
        if (context.Response.HasStarted)
            return;

        context.Response.Clear();
        context.Response.StatusCode = error.Status ?? (int)HttpStatusCode.InternalServerError;
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsync(JsonSerializer.Serialize(error, SerializerOptions));
    }
}
