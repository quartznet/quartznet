using System.Text.Json;

using Quartz.Dashboard.Components.Shared;
using Quartz.Dashboard.Hubs;
using Quartz.Dashboard.Services;

namespace Quartz.Tests.AspNetCore.Dashboard;

/// <summary>
/// A failed run's row on Live Logs says it failed and why (#3992).
/// </summary>
/// <remarks>
/// The <c>JobExecuted</c> payload carries the job's message as its last field, and a row showed the payload cut to 180
/// characters, styled as a success. With the keys a real host gives its jobs, the cut fell before the message, so the
/// row read like a successful run.
/// </remarks>
public class LiveEventTextTest
{
    private static readonly JsonSerializerOptions hubOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    /// <summary>The payload as the hub delivers it to the page: <c>JsonElement</c>, camel-cased.</summary>
    private static JsonElement Executed(string? exceptionMessage)
    {
        JobExecutionResultDto payload = new(
            JobKey: new JobKeyDto("reports-and-reconciliation", "nightly-ledger-reconciliation-job"),
            TriggerKey: new TriggerKeyDto("reports-and-reconciliation", "nightly-ledger-reconciliation-trigger"),
            FireTimeUtc: new DateTimeOffset(2026, 12, 7, 2, 0, 0, TimeSpan.Zero),
            RunTimeMs: 1234,
            Vetoed: false,
            ExceptionMessage: exceptionMessage);

        return JsonSerializer.SerializeToElement(payload, hubOptions);
    }

    [Test]
    public void AFailedRunLeadsWithItsMessage()
    {
        JsonElement payload = Executed("the ledger is locked");
        payload.ToString().IndexOf("the ledger is locked", StringComparison.Ordinal).Should().BeGreaterThan(180,
            "the premise: the message lies past the cut, where the row used to lose it");

        string description = LiveEventText.Describe("JobExecuted", payload);

        description.Should().StartWith("JobExecuted: failed: the ledger is locked · ",
            "the message is what the operator is looking for, so it comes before the cut payload");
    }

    [Test]
    public void AFailedRunIsAnErrorRow()
    {
        LiveEventText.FailureMessageOf("JobExecuted", Executed("the ledger is locked")).Should().Be("the ledger is locked",
            "the page styles a JobExecuted row with a message as an error rather than as a success");
    }

    [Test]
    public void ASuccessfulRunReadsAsBefore()
    {
        JsonElement payload = Executed(exceptionMessage: null);

        LiveEventText.FailureMessageOf("JobExecuted", payload).Should().BeNull("nothing failed");
        LiveEventText.Describe("JobExecuted", payload).Should().StartWith("JobExecuted: {",
            "a successful run's row is the payload, as it was")
            .And.EndWith("…", "cut to 180 characters as before");
    }

    [Test]
    public void OnlyARunCanFail()
    {
        LiveEventText.FailureMessageOf("JobExecuting", Executed("the ledger is locked")).Should().BeNull(
            "only JobExecuted reports how a run ended");
    }
}
