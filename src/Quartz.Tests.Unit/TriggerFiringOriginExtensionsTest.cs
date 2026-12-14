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

using Quartz.Core;
using Quartz.Extensibility;
using Quartz.Impl;
using Quartz.Impl.Triggers;

namespace Quartz.Tests.Unit;

/// <summary>
/// What a stored trigger says about why its firings run and who asked for them, before they run (#4586). The
/// triggers a real store hands back are in <c>FiringOccurrenceThroughAStoreTest</c>.
/// </summary>
public sealed class TriggerFiringOriginExtensionsTest
{
    private static readonly DateTimeOffset due = new(2026, 9, 10, 2, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset slot = new(2026, 9, 9, 2, 0, 0, TimeSpan.Zero);

    [Test]
    public void TheTriggerTriggerJobStoresIsManualAndNamesItsRequester()
    {
        JobDataMap data = new();
        ManualFiring.StampRequester(data, "alice");
        SimpleTriggerImpl trigger = ManualFiring.CreateTrigger(new JobKey("export", "reports"), data, executionGroup: null, TimeProvider.System);

        trigger.GetFiringOrigin().Should().Be(FiringOrigin.Manual);
        trigger.GetRequestedBy().Should().Be("alice");
    }

    [Test]
    public void AManualTriggerNobodyNamedNamesNobody()
    {
        SimpleTriggerImpl trigger = ManualFiring.CreateTrigger(new JobKey("export", "reports"), data: null, executionGroup: null, TimeProvider.System);

        trigger.GetFiringOrigin().Should().Be(FiringOrigin.Manual);
        trigger.GetRequestedBy().Should().BeNull();
    }

    [Test]
    public void ABackfillTriggerIsABackfillAndNamesItsRequester()
    {
        ITrigger trigger = Trigger(backfillSlot: slot, requestedBy: "ops");

        trigger.GetFiringOrigin().Should().Be(FiringOrigin.Backfill);
        trigger.GetRequestedBy().Should().Be("ops", "a backfill's trigger carries its requester as a manual one does");
    }

    [Test]
    public void ABackfillOfAManualTriggerIsABackfill()
    {
        ITrigger trigger = Trigger(manual: "true", backfillSlot: slot);

        trigger.GetFiringOrigin().Should().Be(FiringOrigin.Backfill, "a backfill copies its trigger's data, so it carries both marks");
    }

    [Test]
    public void AScheduledTriggerNamesNobodyEvenWithTheKeyInItsData()
    {
        ITrigger trigger = Trigger(requestedBy: "alice");

        trigger.GetFiringOrigin().Should().Be(FiringOrigin.Schedule);
        trigger.GetRequestedBy().Should().BeNull("a scheduled firing names nobody, as its occurrence does");
    }

    [Test]
    public void ARequesterIsReadCutAndABlankOneIsNobody()
    {
        ITrigger longOne = Trigger(manual: "true", requestedBy: new string('x', TriggerJobOptions.MaxRequestedByLength + 50));
        ITrigger blank = Trigger(manual: "true", requestedBy: "  ");

        longOne.GetRequestedBy().Should().HaveLength(TriggerJobOptions.MaxRequestedByLength);
        blank.GetRequestedBy().Should().BeNull();
    }

    /// <summary>
    /// The stored trigger answers what the firing's occurrence answers, for every mark and its absence, because
    /// both ask the same reading.
    /// </summary>
    [Test]
    public void ATriggerAnswersWhatItsFiringsOccurrenceAnswers()
    {
        ITrigger[] triggers =
        [
            Trigger(),
            Trigger(requestedBy: "alice"),
            Trigger(manual: "true"),
            Trigger(manual: "true", requestedBy: "alice"),
            Trigger(manual: "false", requestedBy: "alice"),
            Trigger(manual: "yes", requestedBy: "alice"),
            Trigger(backfillSlot: slot),
            Trigger(backfillSlot: slot, requestedBy: "ops"),
            Trigger(manual: "true", backfillSlot: slot, requestedBy: "ops"),
        ];

        foreach (ITrigger trigger in triggers)
        {
            using JobExecutionContextImpl context = JobExecutionContextBuilder.For(new NoOpJob())
                .WithTrigger(trigger)
                .FiredAt(due, due)
                .Build();
            FiringOccurrence occurrence = context.GetOccurrence();

            trigger.GetFiringOrigin().Should().Be(occurrence.Origin, "for {0}", Describe(trigger));
            trigger.GetRequestedBy().Should().Be(occurrence.RequestedBy, "for {0}", Describe(trigger));
        }
    }

    [Test]
    public void ATriggerWithNoDataIsReadWithoutCreatingAMap()
    {
        SimpleTriggerImpl trigger = (SimpleTriggerImpl) TriggerBuilder.Create()
            .WithIdentity("t-export", "reports")
            .StartAt(due)
            .Build();
        trigger.JobDataMapOrNull.Should().BeNull("the premise: a trigger built with no data has no map");

        trigger.GetFiringOrigin().Should().Be(FiringOrigin.Schedule);
        trigger.GetRequestedBy().Should().BeNull();

        trigger.JobDataMapOrNull.Should().BeNull("asking a trigger for a mark it cannot carry must not create a map (#3802)");
    }

    [Test]
    public void ANullTriggerIsRefused()
    {
        Action origin = () => ((ITrigger) null!).GetFiringOrigin();
        Action requester = () => ((ITrigger) null!).GetRequestedBy();

        origin.Should().Throw<ArgumentNullException>().WithParameterName("trigger");
        requester.Should().Throw<ArgumentNullException>().WithParameterName("trigger");
    }

    private static ITrigger Trigger(string? manual = null, DateTimeOffset? backfillSlot = null, string? requestedBy = null)
    {
        ITrigger trigger = TriggerBuilder.Create()
            .WithIdentity("t-export", "reports")
            .ForJob("export", "reports")
            .StartAt(due)
            .Build();

        if (manual is not null)
        {
            trigger.JobDataMap[SchedulerConstants.ManualTrigger] = manual;
        }

        if (backfillSlot is { } value)
        {
            trigger.JobDataMap.PutAsString(SchedulerConstants.BackfillOriginalFireTime, value);
        }

        if (requestedBy is not null)
        {
            // Spelled as a map would, not stamped: the reader cuts and blanks it itself.
            trigger.JobDataMap[SchedulerConstants.RequestedBy] = requestedBy;
        }

        return trigger;
    }

    private static string Describe(ITrigger trigger) => string.Join(", ", trigger.JobDataMap.Select(pair => $"{pair.Key}={pair.Value}"));

    private sealed class NoOpJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default) => default;
    }
}
