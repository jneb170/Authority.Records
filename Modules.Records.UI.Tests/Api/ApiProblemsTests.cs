using FluentValidation;
using FluentValidation.Results;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Attachments.Commands.AddAttachment;
using Modules.Records.Application.Common.Exceptions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.UI.Api;

namespace Modules.Records.UI.Tests.Api;

/// <summary>How each exception the MediatR pipeline throws becomes an HTTP status (see <see cref="ApiProblems"/>).</summary>
public sealed class ApiProblemsTests
{
    [Fact]
    public void ValidationFailure_Is400_WithErrorsByProperty()
    {
        var result = ApiProblems.ForException(new ValidationException(
        [
            new ValidationFailure("Details.Description", "Too long."),
            new ValidationFailure("Details.Description", "Too long."),
            new ValidationFailure("Details.CFSNum", "Bad."),
        ]));

        var problem = Assert.IsType<ProblemHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, problem.StatusCode);
        var details = Assert.IsType<HttpValidationProblemDetails>(problem.ProblemDetails);
        Assert.Equal(["Too long."], details.Errors["Details.Description"]);
        Assert.Equal(["Bad."], details.Errors["Details.CFSNum"]);
        Assert.Equal("validation", details.Extensions["code"]);
    }

    [Fact]
    public void AnAttachmentFileRefusedForItsSizeOrKind_TakesTheStatusItsCodeNames_WithItsErrors()
    {
        var tooLarge = Assert.IsType<ProblemHttpResult>(ApiProblems.ForException(new ValidationException(
            [new ValidationFailure("Upload", "Too large.") { ErrorCode = AddAttachmentValidator.TooLargeCode }])));
        Assert.Equal(StatusCodes.Status413PayloadTooLarge, tooLarge.StatusCode);
        Assert.Equal(ApiProblems.TooLargeCode, tooLarge.ProblemDetails.Extensions["code"]);
        Assert.Equal(["Too large."], Assert.IsType<HttpValidationProblemDetails>(tooLarge.ProblemDetails).Errors["Upload"]);

        var kind = Assert.IsType<ProblemHttpResult>(ApiProblems.ForException(new ValidationException(
        [
            new ValidationFailure("Upload", "Not a kind this agency takes.") { ErrorCode = AttachmentRefusalCodes.KindNotAllowed },
            new ValidationFailure("Title", "Required."),
        ])));
        Assert.Equal(StatusCodes.Status415UnsupportedMediaType, kind.StatusCode);
        Assert.Equal(ApiProblems.AttachmentKindNotAllowedCode, kind.ProblemDetails.Extensions["code"]);
        Assert.Equal(2, Assert.IsType<HttpValidationProblemDetails>(kind.ProblemDetails).Errors.Count);
    }

    [Fact]
    public void AnAttachmentWithheldOrNotServed_IsNotFound_WithItsCodeLoggedOnly()
    {
        foreach (var hidden in new Exception[] { new AttachmentWithheldException(), new AttachmentUnavailableException("pending scan") })
        {
            var problem = Assert.IsType<ProblemHttpResult>(ApiProblems.ForException(hidden));
            Assert.Equal(StatusCodes.Status404NotFound, problem.StatusCode);
            Assert.Equal(ApiProblems.NotFoundCode, problem.ProblemDetails.Extensions["code"]);
        }

        Assert.Equal(AttachmentWithheldException.Code, ApiProblems.LoggedOnlyCode(new AttachmentWithheldException()));
        Assert.Equal(AttachmentUnavailableException.Code, ApiProblems.LoggedOnlyCode(new AttachmentUnavailableException("pending scan")));
        Assert.Null(ApiProblems.LoggedOnlyCode(new InvalidOperationException("Incident record not found.")));

        var integrity = Assert.IsType<ProblemHttpResult>(ApiProblems.ForException(new AttachmentIntegrityException()));
        Assert.Equal(StatusCodes.Status500InternalServerError, integrity.StatusCode);
        Assert.Equal(ApiProblems.AttachmentIntegrityCode, integrity.ProblemDetails.Extensions["code"]);
    }

    [Theory]
    [InlineData("record.locked", StatusCodes.Status409Conflict)]
    [InlineData("record.lock.required", StatusCodes.Status409Conflict)]
    [InlineData("record.lock.ownership", StatusCodes.Status409Conflict)]
    [InlineData("record.lock.release.denied", StatusCodes.Status409Conflict)]
    [InlineData("incident.incidentnum.empty", StatusCodes.Status422UnprocessableEntity)]
    [InlineData("record.closed.lock", StatusCodes.Status422UnprocessableEntity)]
    [InlineData("record.lock.takeover.reason", StatusCodes.Status422UnprocessableEntity)]
    [InlineData("record.lock.takeover.denied", StatusCodes.Status422UnprocessableEntity)]
    [InlineData("record.lock.takeover.free", StatusCodes.Status422UnprocessableEntity)]
    [InlineData("record.lock.takeover.conflict", StatusCodes.Status409Conflict)]
    public void DomainRefusal_IsLockConflictOrUnprocessable(string code, int status)
    {
        var problem = Assert.IsType<ProblemHttpResult>(ApiProblems.ForException(new DomainException(code, "Refused.")));

        Assert.Equal(status, problem.StatusCode);
        Assert.Equal(code, problem.ProblemDetails.Extensions["code"]);
        Assert.Equal("Refused.", problem.ProblemDetails.Detail);
    }

    [Fact]
    public void TakeoverRaceCode_IsTheOneTheTakeoverHandlersThrow()
    {
        // LockTakeover is internal to the application layer; the API keeps its own copy of the code.
        var lockTakeover = typeof(Modules.Records.Application.Abstractions.Permissions).Assembly
            .GetType("Modules.Records.Application.Common.Locks.LockTakeover", throwOnError: true)!;
        var code = lockTakeover.GetField("ConflictCode")!.GetValue(null);

        Assert.Equal(ApiProblems.LockTakeoverConflictCode, code);
    }

    [Fact]
    public void Status_ForTheOtherKnownExceptions()
    {
        Assert.Equal(StatusCodes.Status403Forbidden, StatusOf(new UnauthorizedAccessException("No.")));
        Assert.Equal(StatusCodes.Status409Conflict, StatusOf(new DbUpdateConcurrencyException("x")));
        Assert.Equal(StatusCodes.Status429TooManyRequests, StatusOf(new DemoLimitExceededException("Slow down.")));
        Assert.Equal(StatusCodes.Status429TooManyRequests, StatusOf(new AuditLookupLimitExceededException(10, TimeSpan.FromMinutes(5))));
        Assert.Equal(StatusCodes.Status400BadRequest, StatusOf(new BadHttpRequestException("bad json")));
    }

    [Fact]
    public void AStaleVersion_IsTheSameConflictAsTheDatabasesOne_AndSaysWhichRecord()
    {
        var problem = Assert.IsType<ProblemHttpResult>(ApiProblems.ForException(
            new Modules.Records.Domain.Common.Exceptions.RecordVersionConflictException("arrest")));

        Assert.Equal(StatusCodes.Status409Conflict, problem.StatusCode);
        Assert.Equal(ApiProblems.ConcurrencyCode, problem.ProblemDetails.Extensions["code"]);
        Assert.Contains("arrest was changed", problem.ProblemDetails.Detail);
    }

    [Fact]
    public void A_role_change_needing_the_confirmation_or_to_a_retired_role_is_422_with_its_code()
    {
        // Roadmap 1.3R, R10 and R5.
        var confirm = Assert.IsType<ProblemHttpResult>(ApiProblems.ForException(
            new Modules.Records.Application.Roles.ConfirmationRequiredException(
                ["restricted.juvenile", "release.read"], new Dictionary<string, string> { ["restricted.juvenile"] = "Opens records about children." })));
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, confirm.StatusCode);
        Assert.Equal(ApiProblems.ConfirmationRequiredCode, confirm.ProblemDetails.Extensions["code"]);
        Assert.Equal("confirmation-required", ApiProblems.ConfirmationRequiredCode);
        Assert.Equal(new[] { "restricted.juvenile", "release.read" }, (IReadOnlyList<string>)confirm.ProblemDetails.Extensions["permissions"]!);
        // Each with the words the Roles page has for it, for the screen that asks (PR 4a).
        var opens = System.Text.Json.JsonSerializer.SerializeToElement(confirm.ProblemDetails.Extensions["opens"]).EnumerateArray().ToList();
        Assert.Equal(new[] { "restricted.juvenile", "release.read" }, opens.Select(o => o.GetProperty("permission").GetString()));
        Assert.All(opens, o => Assert.False(string.IsNullOrWhiteSpace(o.GetProperty("description").GetString())));
        Assert.Equal("Records release", opens[1].GetProperty("area").GetString());
        // And why restricted access is kept apart, where it is that (PR 6).
        Assert.Equal(["Opens records about children.", null], opens.Select(o => o.GetProperty("reason").GetString()));

        var retired = Assert.IsType<ProblemHttpResult>(ApiProblems.ForException(
            new Modules.Records.Application.Roles.RoleRetiredException("Dispatcher")));
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, retired.StatusCode);
        Assert.Equal("role-retired", retired.ProblemDetails.Extensions["code"]);
        Assert.Contains("Dispatcher is retired", retired.ProblemDetails.Detail);
    }

    [Fact]
    public void ConcurrencyConflict_DoesNotPassOnTheFrameworkMessage()
    {
        var problem = Assert.IsType<ProblemHttpResult>(ApiProblems.ForException(new DbUpdateConcurrencyException("Entity 'Incident' row version 0x00AF")));

        Assert.DoesNotContain("row version", problem.ProblemDetails.Detail);
    }

    [Fact]
    public void ApplicationRefusal_PassesOnItsMessage_AndNotFoundIs404()
    {
        var refused = Assert.IsType<ProblemHttpResult>(ApiProblems.ForException(ThrownByTheApplication("Only active charges can be linked.")));
        var missing = Assert.IsType<ProblemHttpResult>(ApiProblems.ForException(ThrownByTheApplication("Incident not found.")));
        var charges = Assert.IsType<ProblemHttpResult>(ApiProblems.ForException(ThrownByTheApplication("One or more charges were not found.")));

        Assert.Equal(StatusCodes.Status422UnprocessableEntity, refused.StatusCode);
        Assert.Equal("Only active charges can be linked.", refused.ProblemDetails.Detail);
        Assert.Equal(StatusCodes.Status404NotFound, missing.StatusCode);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, charges.StatusCode);
    }

    [Fact]
    public void PropertyItemNotFound_Is404InTheJurisdiction()
    {
        var missing = Assert.IsType<ProblemHttpResult>(ApiProblems.ForException(ThrownByTheApplication("Property item not found.")));

        Assert.Equal(StatusCodes.Status404NotFound, missing.StatusCode);
        Assert.Equal("No property item with that id exists in your jurisdiction.", missing.ProblemDetails.Detail);
    }

    [Fact]
    public void FrameworkInvalidOperation_AndAnythingElse_AreServerErrors()
    {
        InvalidOperationException framework;
        try
        {
            _ = new List<int>().First(); // thrown inside System.Linq, not by this application
            throw new InvalidOperationException("unreachable");
        }
        catch (InvalidOperationException ex)
        {
            framework = ex;
        }

        Assert.Null(ApiProblems.ForException(framework));
        Assert.Null(ApiProblems.ForException(new NullReferenceException()));
    }

    [Fact]
    public void SignInRateLimit_TreatsAnIPv4MappedAddressAsTheSameClient()
    {
        Assert.Equal("203.0.113.7", RecordsApi.ClientAddressKey(System.Net.IPAddress.Parse("::ffff:203.0.113.7")));
        Assert.Equal("203.0.113.7", RecordsApi.ClientAddressKey(System.Net.IPAddress.Parse("203.0.113.7")));
        Assert.Equal("2001:db8::1", RecordsApi.ClientAddressKey(System.Net.IPAddress.Parse("2001:db8::1")));
        Assert.Equal("unknown", RecordsApi.ClientAddressKey(null));
    }

    /// <summary>Roadmap 1.14, A6: a search that could not finish is a 503 with its own code and message, never a 500.</summary>
    [Fact]
    public void A_search_that_timed_out_or_met_a_rebuild_is_503_with_its_code()
    {
        var timedOut = Assert.IsType<ProblemHttpResult>(ApiProblems.ForException(Modules.Records.Application.Search.SearchUnavailableException.TimedOut()));
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, timedOut.StatusCode);
        Assert.Equal("search-timeout", timedOut.ProblemDetails.Extensions["code"]);
        Assert.Equal("The search took too long. Add a word or search one kind.", timedOut.ProblemDetails.Detail);

        var rebuilding = Assert.IsType<ProblemHttpResult>(ApiProblems.ForException(Modules.Records.Application.Search.SearchUnavailableException.Rebuilding()));
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, rebuilding.StatusCode);
        Assert.Equal("search-rebuilding", rebuilding.ProblemDetails.Extensions["code"]);
        Assert.Equal("The lists are being rebuilt. Try again shortly.", rebuilding.ProblemDetails.Detail);
    }

    /// <summary>Roadmap 1.14, A6: a rate limit's refusal is worded by the policy that refused it.</summary>
    [Theory]
    [InlineData(AuthApiEndpoints.SignInRateLimitPolicy, "rate-limited", "Too many sign-in attempts")]
    [InlineData(SearchApiEndpoints.ConcurrencyPolicy, "search-busy", "Too many searches at once")]
    [InlineData("some-later-policy", "rate-limited", "Too many requests")]
    [InlineData(null, "rate-limited", "Too many requests")]
    public void A_rate_limit_refusal_is_worded_by_its_policy(string? policy, string code, string title)
    {
        var http = new DefaultHttpContext();
        var metadata = policy is null ? new EndpointMetadataCollection() : new EndpointMetadataCollection(new Microsoft.AspNetCore.RateLimiting.EnableRateLimitingAttribute(policy));
        http.SetEndpoint(new Endpoint(_ => Task.CompletedTask, metadata, "test"));

        var problem = Assert.IsType<ProblemHttpResult>(RecordsApi.RateLimitRefusal(http));

        Assert.Equal(StatusCodes.Status429TooManyRequests, problem.StatusCode);
        Assert.Equal(code, problem.ProblemDetails.Extensions["code"]);
        Assert.Equal(title, problem.ProblemDetails.Title);
    }

    private static int? StatusOf(Exception exception) =>
        Assert.IsType<ProblemHttpResult>(ApiProblems.ForException(exception)).StatusCode;

    /// <summary>Thrown from a Modules.Records.* assembly (this one), as a handler throws it.</summary>
    private static InvalidOperationException ThrownByTheApplication(string message)
    {
        try
        {
            throw new InvalidOperationException(message);
        }
        catch (InvalidOperationException ex)
        {
            return ex;
        }
    }
}
