using FakeItEasy;

using Quartz.Dashboard.Services;

namespace Quartz.Tests.AspNetCore.Dashboard;

/// <summary>
/// The editor's one translation: fields as text into a <see cref="TriggerDetailsUpdate" /> that names what
/// changed, in the family the trigger belongs to.
/// </summary>
public sealed class TriggerDetailsFormTest
{
    [Test]
    public void AFormLeftAloneAsksForNothing()
    {
        TriggerDetailsForm form = TriggerDetailsForm.From(Cron());

        TriggerDetailsEdit edit = form.Build();

        edit.Update.Should().BeNull("nothing changed, and an empty patch is not worth a round trip");
        edit.Changes.Should().BeEmpty();
        edit.Errors.Should().BeEmpty();
    }

    [TestCase("simple", typeof(SimpleTriggerMisfireInstruction), "FireNow")]
    [TestCase("calendar-interval", typeof(CalendarIntervalTriggerMisfireInstruction), "DoNothing")]
    [TestCase("daily", typeof(DailyTimeIntervalTriggerMisfireInstruction), "DoNothing")]
    [TestCase("recurrence", typeof(RecurrenceTriggerMisfireInstruction), "DoNothing")]
    [TestCase("cron", typeof(CronTriggerMisfireInstruction), "DoNothing")]
    public void AMisfireInstructionIsSentInTheTriggersOwnFamily(string kind, Type instructions, string name)
    {
        ITrigger trigger = kind switch
        {
            "simple" => TriggerBuilder.Create().WithIdentity("t").ForJob("j").WithSimpleSchedule(x => x.WithInterval(TimeSpan.FromMinutes(5)).RepeatForever()).Build(),
            "calendar-interval" => TriggerBuilder.Create().WithIdentity("t").ForJob("j").WithCalendarIntervalSchedule(x => x.WithInterval(1, IntervalUnit.Day)).Build(),
            "daily" => TriggerBuilder.Create().WithIdentity("t").ForJob("j").WithDailyTimeIntervalSchedule(x => x.WithInterval(1, IntervalUnit.Hour)).Build(),
            "recurrence" => TriggerBuilder.Create().WithIdentity("t").ForJob("j").WithRecurrenceSchedule("FREQ=DAILY").Build(),
            _ => Cron()
        };
        TriggerDetailsForm form = TriggerDetailsForm.From(trigger);
        int code = Convert.ToInt32(Enum.Parse(instructions, name), System.Globalization.CultureInfo.InvariantCulture);

        form.MisfireOptions.Select(option => option.Name).Should().BeEquivalentTo(Enum.GetNames(instructions));
        form.MisfireInstruction = code.ToString(System.Globalization.CultureInfo.InvariantCulture);
        TriggerDetailsEdit edit = form.Build();

        edit.Update.Should().NotBeNull();
        edit.Update!.MisfireInstructionCode.Should().Be(code);
        edit.Update.MisfireInstructionFamily.Should().NotBeNull(
            "the typed overload names the family, which is what lets the store refuse a code meant for another one");
        edit.Changes.Should().ContainSingle().Which.Should().EndWith("→ " + name);
        TriggerDetailsForm.MisfireNameOf(trigger).Should().Be(form.MisfireName(trigger.MisfireInstructionCode));
    }

    [Test]
    public void EachFieldThatChangedIsNamedInTheLog()
    {
        TriggerDetailsForm form = TriggerDetailsForm.From(Cron());

        form.ExecutionGroup = "reports";
        form.RetryPolicy = "exp;5;00:00:10;2";
        form.PreferredNodeMode = TriggerDetailsForm.NodeAuto;
        TriggerDetailsEdit edit = form.Build();

        edit.Errors.Should().BeEmpty();
        edit.Update!.ExecutionGroup.Should().Be("reports");
        edit.Update.RetryPolicy.Should().Be(RetryPolicy.Exponential(5, TimeSpan.FromSeconds(10)));
        edit.Update.PreferredNode.Should().Be(PreferredNode.Auto);
        edit.Changes.Should().Equal(
            "execution group (none) → reports",
            "retry policy (none) → exp;5;00:00:10;2",
            "preferred node (none) → auto");
    }

    [Test]
    public void ClearingAPinAndARetryPolicyIsAChangeToNothing()
    {
        ITrigger trigger = TriggerBuilder.Create()
            .WithIdentity("t")
            .ForJob("j")
            .WithPreferredNode(PreferredNode.For("node-a"))
            .WithRetryPolicy(RetryPolicy.Fixed(2, TimeSpan.FromMinutes(1)))
            .WithCronSchedule("0 0 1 * * ?")
            .Build();
        TriggerDetailsForm form = TriggerDetailsForm.From(trigger);
        form.PreferredNodeMode.Should().Be(TriggerDetailsForm.NodeNamed);
        form.PreferredNodeName.Should().Be("node-a");

        form.PreferredNodeMode = TriggerDetailsForm.NodeNone;
        form.RetryPolicy = " ";
        TriggerDetailsEdit edit = form.Build();

        edit.Update!.HasPreferredNode.Should().BeTrue();
        edit.Update.PreferredNode.IsNone.Should().BeTrue();
        edit.Update.HasRetryPolicy.Should().BeTrue();
        edit.Update.RetryPolicy.Should().BeNull("a blank policy is no retries");
        edit.Changes.Should().Contain("preferred node node-a → (none)");
    }

    [Test]
    public void AnAutomaticPinSomeNodeClaimedIsLeftAloneWhileTheChoiceStaysOnAuto()
    {
        ITrigger trigger = A.Fake<ITrigger>();
        A.CallTo(() => trigger.PreferredNode).Returns(PreferredNode.ClaimedBy("node-b"));
        A.CallTo(() => trigger.JobDataMap).Returns(new JobDataMap());
        TriggerDetailsForm form = TriggerDetailsForm.From(trigger);

        form.PreferredNodeMode.Should().Be(TriggerDetailsForm.NodeAuto);
        form.Build().Update.Should().BeNull("auto is still auto, and re-sending it would ask for nothing");
    }

    [Test]
    public void WhatTheFieldsGetWrongIsSaidPerField()
    {
        TriggerDetailsForm form = TriggerDetailsForm.From(Cron());

        form.MisfireInstruction = "soon";
        form.PreferredNodeMode = TriggerDetailsForm.NodeNamed;
        form.PreferredNodeName = "*";
        form.OverlapPolicy = "Sometimes";
        TriggerDetailsEdit edit = form.Build();

        edit.Update.Should().BeNull("an update with any field wrong is not sent");
        edit.Errors.Should().HaveCount(3);
        edit.Errors[0].Should().Be("The misfire instruction must be a whole number.");
        edit.Errors[1].Should().StartWith("Preferred node: ").And.Contain("reserved");
        edit.Errors[2].Should().Be("Overlap policy: 'Sometimes' is not an overlap policy.");

        form.OverlapPolicy = OverlapPolicy.Default.ToString();
        form.PreferredNodeMode = "somewhere";
        form.Build().Errors.Should().Contain("Preferred node: 'somewhere' is not a choice.");
    }

    [Test]
    public void TheMisfireThresholdIsEditedAsATimeSpanAndClearedWithBlank()
    {
        TriggerDetailsForm form = TriggerDetailsForm.From(Cron());
        form.MisfireThreshold.Should().BeEmpty("a trigger on the store's threshold shows nothing to edit");
        form.MisfireThresholdUnavailable.Should().BeNull();

        form.MisfireThreshold = "00:05:00";
        TriggerDetailsEdit set = form.Build();

        set.Errors.Should().BeEmpty();
        set.Update!.HasMisfireThreshold.Should().BeTrue();
        set.Update.MisfireThreshold.Should().Be(TimeSpan.FromMinutes(5));
        set.Changes.Should().Equal("misfire threshold store's → 00:05:00");

        ITrigger tolerant = TriggerBuilder.Create().WithIdentity("t").ForJob("j").WithCronSchedule("0 0 1 * * ?")
            .WithMisfireThreshold(TimeSpan.FromMinutes(5)).Build();
        TriggerDetailsForm clearing = TriggerDetailsForm.From(tolerant);
        clearing.MisfireThreshold.Should().Be("00:05:00");
        clearing.Build().Update.Should().BeNull("an unchanged threshold is not an edit");

        clearing.MisfireThreshold = " ";
        TriggerDetailsEdit cleared = clearing.Build();
        cleared.Update!.HasMisfireThreshold.Should().BeTrue();
        cleared.Update.MisfireThreshold.Should().BeNull("blank puts the trigger back on the store's threshold");
        cleared.Changes.Should().Equal("misfire threshold 00:05:00 → store's");
    }

    [Test]
    public void AThresholdThatIsNotOneIsSaidAndNotSent()
    {
        TriggerDetailsForm form = TriggerDetailsForm.From(Cron());

        form.MisfireThreshold = "soon";
        TriggerDetailsEdit edit = form.Build();

        edit.Update.Should().BeNull();
        edit.Errors.Should().ContainSingle().Which.Should().StartWith("Misfire threshold: 'soon' is not a misfire threshold.");
    }

    [Test]
    public void ATriggerOutsideTriggerBaseHasItsThresholdDisabledWithTheReason()
    {
        ITrigger trigger = A.Fake<ITrigger>();
        A.CallTo(() => trigger.JobDataMap).Returns(new JobDataMap());
        TriggerDetailsForm form = TriggerDetailsForm.From(trigger);

        form.MisfireThresholdUnavailable.Should().Contain("cannot carry a misfire threshold");
        form.MisfireThreshold = "00:05:00";
        form.Build().Update.Should().BeNull("a threshold such a trigger cannot carry is not offered, so it is not sent");
        TriggerDetailsForm.MisfireThresholdOf(trigger).Should().Be("Store's");
    }

    [Test]
    public void TheJobTimeoutIsEditedAsATimeSpanZeroForNoneAndClearedWithBlank()
    {
        TriggerDetailsForm form = TriggerDetailsForm.From(Cron());
        form.JobTimeout.Should().BeEmpty("a trigger with no budget of its own shows nothing to edit");
        TriggerDetailsForm.JobTimeoutOf(Cron().JobDataMap).Should().Be("\u2014");

        form.JobTimeout = "00:10:00";
        TriggerDetailsEdit set = form.Build();

        set.Errors.Should().BeEmpty();
        set.Update!.HasJobDataMap.Should().BeTrue("the budget is the trigger's data, so it is sent in the map the update replaces");
        set.Update.JobDataMap!.GetString(SchedulerConstants.JobTimeout).Should().Be("00:10:00");
        set.Changes.Should().Equal(["job timeout inherited → 00:10:00"], "the map is sent, but only the budget changed, and that is what is said");

        ITrigger unbounded = TriggerBuilder.Create().WithIdentity("t").ForJob("j").WithCronSchedule("0 0 1 * * ?")
            .UsingJobData("region", "eu")
            .WithJobTimeout(TimeSpan.Zero)
            .Build();
        TriggerDetailsForm.JobTimeoutOf(unbounded.JobDataMap).Should().Be("None", "zero is a trigger whose firings have no timeout");
        TriggerDetailsForm clearing = TriggerDetailsForm.From(unbounded);
        clearing.JobTimeout.Should().Be("00:00:00");
        clearing.JobDataMap.ContainsKey(SchedulerConstants.JobTimeout).Should().BeFalse(
            "the field is the one place the form shows the budget, so the map editor does not show a copy that goes stale as it is edited");
        clearing.Build().Update.Should().BeNull("an unchanged budget is not an edit");

        clearing.JobTimeout = " ";
        TriggerDetailsEdit cleared = clearing.Build();
        cleared.Update!.JobDataMap!.ContainsKey(SchedulerConstants.JobTimeout).Should().BeFalse("blank takes the trigger's own budget away");
        cleared.Update.JobDataMap!.GetString("region").Should().Be("eu", "and leaves the rest of its data as it was");
        cleared.Changes.Should().Equal("job timeout none → inherited");
    }

    [Test]
    public void ABudgetAndTheDataEditedTogetherAreBothSent()
    {
        TriggerDetailsForm form = TriggerDetailsForm.From(Cron());

        form.JobTimeout = "00:01:00";
        form.JobDataMap["region"] = "eu";
        TriggerDetailsEdit edit = form.Build();

        edit.Update!.JobDataMap!.GetString(SchedulerConstants.JobTimeout).Should().Be("00:01:00",
            "an edit of the map does not lose the budget written into it");
        edit.Update.JobDataMap!.GetString("region").Should().Be("eu");
        edit.Changes.Should().Contain("job timeout inherited → 00:01:00").And.Contain(change => change.StartsWith("job data map", StringComparison.Ordinal));
    }

    [TestCase("00:05:00", "00:05:00")]
    [TestCase("soon", "")]
    public void AnEntryEditedBesideAnUnchangedBudgetKeepsTheBudgetAsStored(string stored, string shown)
    {
        ITrigger bounded = TriggerBuilder.Create().WithIdentity("t").ForJob("j").WithCronSchedule("0 0 1 * * ?")
            .UsingJobData(SchedulerConstants.JobTimeout, stored)
            .Build();
        TriggerDetailsForm form = TriggerDetailsForm.From(bounded);
        form.JobTimeout.Should().Be(shown, "a value that does not parse is no budget, and the field shows none");

        form.JobDataMap["region"] = "eu";
        TriggerDetailsEdit edit = form.Build();

        edit.Update!.JobDataMap!.GetString(SchedulerConstants.JobTimeout).Should().Be(stored,
            "the map is sent whole, so a budget the field did not change goes back as it was stored");
        edit.Changes.Should().ContainSingle().Which.Should().StartWith("job data map");
    }

    [TestCase("-00:05:00")]
    [TestCase("300")]
    public void AJobTimeoutThatIsNotOneIsSaidAndNotSent(string written)
    {
        TriggerDetailsForm form = TriggerDetailsForm.From(Cron());

        form.JobTimeout = written;
        TriggerDetailsEdit edit = form.Build();

        edit.Update.Should().BeNull();
        edit.Errors.Should().ContainSingle().Which.Should().StartWith($"Job timeout: '{written}' is not a job timeout.");
    }

    [Test]
    public void ASimpleTriggerIsOfferedMeasuringFromCompletionAndACronTriggerIsNot()
    {
        TriggerDetailsForm form = TriggerDetailsForm.From(TriggerBuilder.Create().WithIdentity("t").ForJob("j")
            .WithSimpleSchedule(x => x.WithInterval(TimeSpan.FromMinutes(5)).RepeatForever())
            .Build());
        form.OffersMeasureIntervalFromCompletion.Should().BeTrue();
        form.MeasureIntervalFromCompletion.Should().BeFalse();
        form.Build().Update.Should().BeNull("an unchanged setting is not an edit");

        form.MeasureIntervalFromCompletion = true;
        TriggerDetailsEdit edit = form.Build();

        edit.Errors.Should().BeEmpty();
        edit.Update!.HasMeasureIntervalFromCompletion.Should().BeTrue();
        edit.Update.MeasureIntervalFromCompletion.Should().BeTrue();
        edit.Changes.Should().Equal("interval measured from scheduled time → completion");

        TriggerDetailsForm cron = TriggerDetailsForm.From(Cron());
        cron.OffersMeasureIntervalFromCompletion.Should().BeFalse("only a simple trigger has an interval to measure");
        cron.MeasureIntervalFromCompletion = true;
        cron.Build().Update.Should().BeNull("a setting the trigger cannot carry is not offered, so it is not sent");
    }

    private static ITrigger Cron()
    {
        return TriggerBuilder.Create().WithIdentity("t").ForJob("j").WithCronSchedule("0 0 1 * * ?").Build();
    }
}
