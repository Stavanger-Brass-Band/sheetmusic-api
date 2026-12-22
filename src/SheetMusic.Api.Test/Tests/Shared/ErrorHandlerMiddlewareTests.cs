using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Parts.Errors;
using SheetMusic.Api.Sets.Errors;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Users.Errors;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Tests.Shared;

public class ErrorHandlerMiddlewareTests
{
    public static TheoryData<Exception, LogLevel, int> Cases => new()
    {
        { new NotFoundError("sets/123/parts/456.pdf"), LogLevel.Information, StatusCodes.Status404NotFound },
        { new PartAlreadyExistsError("Cornet 1"), LogLevel.Warning, StatusCodes.Status409Conflict },
        { new MissingInputError("Title"), LogLevel.Warning, StatusCodes.Status400BadRequest },
        { new RoleNotMappedError("Dirigent"), LogLevel.Error, StatusCodes.Status409Conflict },
        { new BlobInteractionError("storage down", new IOException()), LogLevel.Error, StatusCodes.Status424FailedDependency },
        { new OcrConfigurationError(), LogLevel.Error, StatusCodes.Status503ServiceUnavailable },
        { new InvalidOperationException("boom"), LogLevel.Error, StatusCodes.Status500InternalServerError },
        // A timeout while the caller is still waiting is a failure, unlike an aborted request.
        { new TaskCanceledException("timeout"), LogLevel.Error, StatusCodes.Status500InternalServerError },
    };

    [Fact]
    public async Task Invoke_ShouldNotLogFailure_WhenCallerAbortedRequest()
    {
        var logger = new RecordingLogger<ErrorHandlerMiddleware>();
        var middleware = new ErrorHandlerMiddleware(_ => throw new TaskCanceledException(), logger);
        var context = new DefaultHttpContext { RequestAborted = new CancellationToken(canceled: true) };

        await middleware.Invoke(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status499ClientClosedRequest);
        logger.Levels.Should().ContainSingle().Which.Should().Be(LogLevel.Information);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Invoke_ShouldLogAtLevelMatchingErrorKind(Exception exception, LogLevel expectedLevel, int expectedStatus)
    {
        var logger = new RecordingLogger<ErrorHandlerMiddleware>();
        var middleware = new ErrorHandlerMiddleware(_ => throw exception, logger);
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();

        await middleware.Invoke(context);

        context.Response.StatusCode.Should().Be(expectedStatus);
        logger.Levels.Should().ContainSingle().Which.Should().Be(expectedLevel);
    }
}
