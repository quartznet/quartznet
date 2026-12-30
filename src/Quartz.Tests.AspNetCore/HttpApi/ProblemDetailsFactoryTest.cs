using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

using Quartz.HttpApiContract;

namespace Quartz.Tests.AspNetCore.HttpApi;

/// <summary>
/// The problem details the core factory writes are the bodies the HTTP API's wire snapshots pin, member
/// for member: one failure is one body whichever carrier answers it.
/// </summary>
/// <remarks>
/// The snapshots are <c>WireFormatSnapshotTest</c>'s, written by ASP.NET Core's <c>Results.Problem</c>
/// through the API; the factory is what the dashboard agent answers with, with no ASP.NET Core in its
/// process. Reading the snapshot files here is what holds the two to each other.
/// </remarks>
public sealed class ProblemDetailsFactoryTest
{
    private static IEnumerable<TestCaseData> Snapshots()
    {
        yield return new TestCaseData(new SchedulerException("The scheduler has been shut down"), "SchedulerExceptionProblemDetailsBody")
            .SetName("a scheduler's refusal");
        yield return new TestCaseData(new InvalidOperationException("Something the API never promised"), "ServerFaultProblemDetailsBody")
            .SetName("a fault the caller cannot act on");
        yield return new TestCaseData(NotFoundException.ForJob(new JobKey("no-such-job", "DummyGroup")), "UnknownJobProblemDetailsBody")
            .SetName("an unknown job");
        yield return new TestCaseData(NotFoundException.ForScheduler("no-such-scheduler"), "UnknownSchedulerProblemDetailsBody")
            .SetName("an unknown scheduler");
        yield return new TestCaseData(new InvalidRequestException("Request validation failed: Job detail is missing name"), "ValidationProblemDetailsBody")
            .SetName("a request refused as malformed");
        yield return new TestCaseData(ForbiddenException.ForReadOnlyApi(), "ReadOnlyRefusalProblemDetailsBody")
            .SetName("a read-only refusal");
        yield return new TestCaseData(new NotServedException(new NotSupportedException("The history store keeps no per-job run status.")), "NotServedProblemDetailsBody")
            .SetName("a read the store does not serve");
    }

    [TestCaseSource(nameof(Snapshots))]
    public void TheFactoryWritesTheBodyTheApiWrites(Exception exception, string snapshot)
    {
        ProblemDetailsDto problem = ProblemDetailsFactory.Create(ProblemDetailsFactory.Classify(exception, includeStackTrace: false));
        byte[] written = JsonSerializer.SerializeToUtf8Bytes(problem, HttpApiJsonContext.Default.ProblemDetailsDto);

        JsonNode expected = JsonNode.Parse(File.ReadAllText(Snapshot.VerifiedPath($"WireFormatSnapshotTest_{snapshot}", "json")))!;
        JsonNode actual = JsonNode.Parse(written)!;

        JsonNode.DeepEquals(actual, expected).Should().BeTrue(
            $"the agent's {snapshot} is the API's, and the factory wrote {actual.ToJsonString()} where the snapshot holds {expected.ToJsonString()}");
    }

    /// <summary>
    /// The agent's own <c>413</c>, a page too large for its channel, is written as ASP.NET Core 10 writes a
    /// <c>413</c>.
    /// </summary>
    [Test]
    public void AStatusTheAgentAloneAnswersHasTheTablesTypeAndTitle()
    {
        ProblemDetailsDto problem = ProblemDetailsFactory.Create(HttpStatusCode.RequestEntityTooLarge, "too big");
        string written = JsonSerializer.Serialize(problem, HttpApiJsonContext.Default.ProblemDetailsDto);

        written.Should().Be("""{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.14","title":"Content Too Large","status":413,"detail":"too big"}""",
            "the table is ASP.NET Core 10's, which names a 413");
    }

    [Test]
    public void AStatusOutsideTheTableIsWrittenWithoutATypeOrTitle()
    {
        ProblemDetailsDto problem = ProblemDetailsFactory.Create(HttpStatusCode.TooManyRequests, "slow down");
        string written = JsonSerializer.Serialize(problem, HttpApiJsonContext.Default.ProblemDetailsDto);

        written.Should().Be("""{"status":429,"detail":"slow down"}""",
            "no carrier of the contract answers one, so the factory guesses nothing for it");
    }

    /// <summary>
    /// The table the HTTP API now hands <c>Results.Problem</c> as well, so its <c>500</c> keeps the title
    /// ASP.NET Core 10 wrote: 11 writes <c>Internal Server Error</c> when it is asked to choose
    /// (dotnet/aspnetcore#65590).
    /// </summary>
    [Test]
    public void TheServerFaultTitleIsTheOneAspNetCore10Wrote()
    {
        ProblemDetailsFactory.Defaults(500).Should().Be(("https://tools.ietf.org/html/rfc9110#section-15.6.1", "An error occurred while processing your request."));
    }

    /// <summary>
    /// Every status the running ASP.NET Core has a type for, the table has with the same type and title, and
    /// every status it has none for, the table leaves alone; a <c>500</c>'s title is the one exception, and
    /// it is ASP.NET Core 10's on every runtime.
    /// </summary>
    /// <remarks>
    /// Asked of the framework itself, through the result <c>Results.Problem</c> builds when it is given a
    /// status alone, so that the .NET 11 leg says so when a later ASP.NET Core changes another entry.
    /// </remarks>
    [Test]
    public void TheTableIsTheOneAspNetCoreWrites()
    {
        List<string> different = [];

        for (int status = 400; status < 600; status++)
        {
            ProblemDetails framework = ((ProblemHttpResult) Results.Problem(statusCode: status)).ProblemDetails;
            (string? type, string? title) = ProblemDetailsFactory.Defaults(status);

            string? expectedTitle = framework.Type is null ? null : framework.Title;
            if (status == 500)
            {
                expectedTitle = "An error occurred while processing your request.";
            }

            if (type != framework.Type || title != expectedTitle)
            {
                different.Add($"{status}: the table has ({type}, {title}) and ASP.NET Core {Environment.Version} ({framework.Type}, {framework.Title})");
            }
        }

        different.Should().BeEmpty("one failure is one body whichever carrier writes it, and the agent's carrier writes from the table alone");
    }

    /// <summary>
    /// Stored JSON that cannot be read is not the caller's own, and it can hold a value that is masked for them
    /// (<c>MaskedJobDataKeys</c>): neither the failure's quote of it nor its cause's is in the answer.
    /// </summary>
    [Test]
    public void StoredJsonThatCannotBeReadIsNotQuotedToTheCaller()
    {
        JsonSerializationException failure = JsonSerializationException.Unreadable(
            """{"password":"hunter2","region":"""u8.ToArray(), new JsonException("'hunter2' is not valid"));

        ProblemClassification answer = ProblemDetailsFactory.Classify(failure, includeStackTrace: false);

        answer.Status.Should().Be(HttpStatusCode.BadRequest);
        answer.ExceptionType.Should().Be(nameof(JsonSerializationException));
        answer.Detail.Should().NotContain("hunter2").And.Contain("could not be deserialized");
    }

    [Test]
    public void AStackTraceIsCarriedAsTheApiCarriesIt()
    {
        ProblemDetailsDto problem = ProblemDetailsFactory.Create(ProblemDetailsFactory.Classify(new SchedulerException("refused"), includeStackTrace: true), "   at Somewhere()");

        problem.Extensions.Should().ContainKey(HttpApiConstants.ProblemDetailsStackTrace)
            .WhoseValue.GetString().Should().Be("   at Somewhere()");
        problem.Extensions.Should().ContainKey(HttpApiConstants.ProblemDetailsExceptionType)
            .WhoseValue.GetString().Should().Be(nameof(SchedulerException), "the trace joins the type rather than replacing it");
    }
}
