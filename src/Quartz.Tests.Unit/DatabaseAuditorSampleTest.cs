#region License

/*
 * All content copyright Marko Lahma, unless otherwise indicated. All rights reserved.
 *
 * Licensed under the Apache License, Version 2.0 (the "License"); you may not
 * use this file except in compliance with the License. You may obtain a copy
 * of the License at
 *
 *   http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS, WITHOUT
 * WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied. See the
 * License for the specific language governing permissions and limitations
 * under the License.
 *
 */

#endregion

#nullable enable

using System.Security.Claims;

using FakeItEasy;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using Quartz.Documentation.Samples.Packages;

namespace Quartz.Tests.Unit;

/// <summary>
/// The auditor the dashboard page shows (#4505), over a SQLite database in memory: the intent written in
/// <c>Authorize</c> is completed by its own action's <c>Record</c>, and never by an action that only names its id.
/// </summary>
/// <remarks>
/// On a refusal <c>Record</c> is handed the action as asked, so its requester is the caller's word: an HTTP caller can
/// send <c>requestedBy: "audit:1"</c>. The sample has to treat that as a claim, not as its own id.
/// </remarks>
public sealed class DatabaseAuditorSampleTest
{
    private SqliteConnection connection = null!;
    private ServiceProvider services = null!;
    private DatabaseAuditor auditor = null!;

    [SetUp]
    public async Task SetUp()
    {
        connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();

        ServiceCollection collection = new();
        collection.AddDbContextFactory<AuditDbContext>(options => options.UseSqlite(connection));
        services = collection.BuildServiceProvider();

        IDbContextFactory<AuditDbContext> contexts = services.GetRequiredService<IDbContextFactory<AuditDbContext>>();
        await using (AuditDbContext db = await contexts.CreateDbContextAsync())
        {
            await db.Database.EnsureCreatedAsync();
        }

        IHostEnvironment environment = A.Fake<IHostEnvironment>();
        A.CallTo(() => environment.EnvironmentName).Returns(Environments.Development);
        auditor = new DatabaseAuditor(contexts, environment, TimeProvider.System);
    }

    [TearDown]
    public async Task TearDown()
    {
        await services.DisposeAsync();
        await connection.DisposeAsync();
    }

    /// <summary>
    /// The intent is completed by the action it was written for: the requester <c>Record</c> is handed is the id
    /// <c>Allow</c> named.
    /// </summary>
    [Test]
    public async Task AnAllowedChangeCompletesItsOwnEntry()
    {
        OperatorAction asked = Action("alice", OperatorChannel.HttpApi, requestedBy: "alice");
        OperatorActionDecision decision = await auditor.Authorize(asked);

        decision.Allowed.Should().BeTrue();
        decision.RequestedBy.Should().Be("audit:1");

        await auditor.Record(asked with { RequestedBy = decision.RequestedBy }, new OperatorActionOutcome(OperatorActionResult.Done));

        List<AuditEntry> entries = await Entries();
        entries.Should().ContainSingle();
        entries[0].Result.Should().Be("Done");
    }

    /// <summary>
    /// A caller who names another entry's id is refused by the sample's own check, and the refusal is recorded as an
    /// entry of its own: the open intent it named stays open, and nobody's entry is overwritten.
    /// </summary>
    [Test]
    public async Task ARefusalNamingAnotherEntrysIdIsRecordedAsANewEntry()
    {
        OperatorAction alices = Action("alice", OperatorChannel.HttpApi, requestedBy: "alice");
        (await auditor.Authorize(alices)).RequestedBy.Should().Be("audit:1");

        // What the dispatcher does with a refusal: Record is handed the action as asked.
        OperatorAction spoofed = Action("mallory", OperatorChannel.HttpApi, requestedBy: "audit:1");
        OperatorActionDecision refusal = await auditor.Authorize(spoofed);
        refusal.Allowed.Should().BeFalse("the caller named somebody other than themselves");
        await auditor.Record(spoofed, new OperatorActionOutcome(OperatorActionResult.Refused) { Message = refusal.Reason });

        List<AuditEntry> entries = await Entries();
        entries.Should().HaveCount(2);
        entries[0].User.Should().Be("alice");
        entries[0].Result.Should().BeNull("alice's change is still open, and only its own Record completes it");
        entries[1].User.Should().Be("mallory");
        entries[1].Result.Should().Be("Refused");
    }

    /// <summary>
    /// An entry that has ended is never reopened, even by the same user's same operation naming its id: a role's
    /// refusal of a later attempt is an entry of its own.
    /// </summary>
    [Test]
    public async Task AnEntryThatHasEndedIsNotOverwritten()
    {
        OperatorAction first = Action("alice", OperatorChannel.Dashboard, requestedBy: "alice");
        OperatorActionDecision decision = await auditor.Authorize(first);
        await auditor.Record(first with { RequestedBy = decision.RequestedBy }, new OperatorActionOutcome(OperatorActionResult.Done));

        // A role refused the next attempt before any auditor was asked; its requester happens to read audit:1.
        await auditor.Record(
            Action("alice", OperatorChannel.Dashboard, requestedBy: "audit:1"),
            new OperatorActionOutcome(OperatorActionResult.Refused) { Message = "needs Administer" });

        List<AuditEntry> entries = await Entries();
        entries.Select(entry => entry.Result).Should().Equal("Done", "Refused");
    }

    private async Task<List<AuditEntry>> Entries()
    {
        await using AuditDbContext db = await services.GetRequiredService<IDbContextFactory<AuditDbContext>>().CreateDbContextAsync();
        return await db.Entries.AsNoTracking().OrderBy(entry => entry.Id).ToListAsync();
    }

    private static OperatorAction Action(string user, OperatorChannel channel, string? requestedBy) => new()
    {
        Channel = channel,
        User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, user)], "test")),
        Operation = "TriggerJob",
        Access = SchedulerAccess.Operate,
        SchedulerName = "acme",
        Jobs = [new JobKey("nightly", "reports")],
        RequestedBy = requestedBy,
    };
}
