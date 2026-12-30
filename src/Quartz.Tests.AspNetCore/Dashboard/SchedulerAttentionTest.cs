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

using FakeItEasy;

using Microsoft.Extensions.Diagnostics.HealthChecks;

using Quartz.Dashboard.Services;

namespace Quartz.Tests.AspNetCore.Dashboard;

/// <summary>
/// The one reading of what needs attention in a scheduler, which the Overview and the Schedulers page share.
/// </summary>
public class SchedulerAttentionTest
{
    private const string Key = "core";

    private static readonly DateTimeOffset now = new(2026, 10, 5, 14, 23, 0, TimeSpan.Zero);

    private IQuartzApiClient api = null!;

    [SetUp]
    public void SetUp()
    {
        api = A.Fake<IQuartzApiClient>();
        A.CallTo(() => api.QueryTriggers(A<string>._, A<DashboardTriggerQuery>._, A<CancellationToken>._))
            .Returns(new PagedResult<TriggerHeaderDto>([], HasMore: false, TotalCount: 0));
        A.CallTo(() => api.GetJobHealth(A<string>._, A<JobHealthQuery>._, A<CancellationToken>._))
            .Returns(new List<JobHealth>());
    }

    [Test]
    public async Task OverdueIsWhatWaitsMoreThanFiveMinutesPastItsFireTime()
    {
        DateTimeOffset cutoff = now - TimeSpan.FromMinutes(5);
        A.CallTo(() => api.QueryTriggers(Key, A<DashboardTriggerQuery>.That.Matches(query =>
                query.State == TriggerState.Normal && query.NextFireTimeBefore == cutoff && query.Take == 0), A<CancellationToken>._))
            .Returns(new PagedResult<TriggerHeaderDto>([], HasMore: true, TotalCount: 3));

        SchedulerAttention attention = await SchedulerAttention.Read(api, Key, now);

        attention.OverdueCutoff.Should().Be(cutoff);
        attention.Overdue.Should().Be(3);
    }

    [Test]
    public async Task TheJobsNeedingAttentionAreCountedAndTheFailingOnesNotRead()
    {
        A.CallTo(() => api.GetJobHealth(Key, A<JobHealthQuery>._, A<CancellationToken>._))
            .Returns(new List<JobHealth> { Health("a"), Health("b") });

        SchedulerAttention attention = await SchedulerAttention.Read(api, Key, now);

        attention.Jobs.Should().Be(2);
        attention.Failing.Should().BeNull();
        A.CallTo(() => api.QueryJobRunStatuses(A<JobRunStatusQuery>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    [TestCase(7, 7)]
    [TestCase(null, 1)]
    public async Task ASourceThatCannotSayHasItsFailingJobsCounted(int? totalCount, int expected)
    {
        A.CallTo(() => api.GetJobHealth(Key, A<JobHealthQuery>._, A<CancellationToken>._))
            .Throws(new NotSupportedException());
        A.CallTo(() => api.QueryJobRunStatuses(
                A<JobRunStatusQuery>.That.Matches(query => query.SchedulerName == Key && query.Failing == true && query.IncludeTotalCount),
                A<CancellationToken>._))
            .Returns(new PagedResult<JobRunStatus>(
                [new JobRunStatus(Key, new JobKey("a", "reports"), now, JobRunResult.Failed)],
                HasMore: false,
                TotalCount: totalCount));

        SchedulerAttention attention = await SchedulerAttention.Read(api, Key, now);

        attention.Health.Should().BeNull();
        attention.Jobs.Should().Be(expected);
    }

    [Test]
    public async Task WhatNoSourceCanSayIsUnknown()
    {
        A.CallTo(() => api.QueryTriggers(A<string>._, A<DashboardTriggerQuery>._, A<CancellationToken>._))
            .Throws(new NotSupportedException());
        A.CallTo(() => api.GetJobHealth(A<string>._, A<JobHealthQuery>._, A<CancellationToken>._))
            .Throws(new NotSupportedException());
        A.CallTo(() => api.QueryJobRunStatuses(A<JobRunStatusQuery>._, A<CancellationToken>._))
            .Throws(new NotSupportedException());

        SchedulerAttention attention = await SchedulerAttention.Read(api, Key, now);

        attention.Overdue.Should().BeNull();
        attention.Jobs.Should().BeNull();
    }

    [Test]
    public async Task AFailureIsTheCallersToReport()
    {
        A.CallTo(() => api.GetJobHealth(Key, A<JobHealthQuery>._, A<CancellationToken>._))
            .Throws(new InvalidOperationException("the store is not answering"));

        Func<Task> read = () => SchedulerAttention.Read(api, Key, now);

        await read.Should().ThrowAsync<InvalidOperationException>().WithMessage("the store is not answering");
    }

    private static JobHealth Health(string name)
    {
        return new JobHealth
        {
            Job = new JobKey(name, "reports"),
            Status = HealthStatus.Degraded,
            Reasons = [new JobHealthReason { Kind = JobHealthReasonKind.Failing, Status = HealthStatus.Degraded, ConsecutiveFailures = 1 }]
        };
    }
}
