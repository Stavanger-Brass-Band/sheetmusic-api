using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;

namespace SheetMusic.Api.Test.Utility;

public static class ProblemDetailsAssertions
{
    public static async Task ShouldBeValidationProblemForAsync(this HttpResponseMessage response, string input)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, "the response was: {0}", body);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(JsonDefaults.Options);
        problem!.Errors.Should().ContainKey(input);
    }
}
