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

using Quartz.Documentation.Playground;

namespace Quartz.Tests.Unit.Documentation;

/// <summary>
/// The logic behind the "Try a schedule" page. Its project is a WebAssembly application outside the solution, so its
/// source is compiled into this one.
/// </summary>
public sealed class SchedulePreviewTest
{
    private static readonly DateTimeOffset Now = new(2027, 3, 26, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public void AnExpressionHasItsMeaningItsRunsAndItsCode()
    {
        SchedulePreview preview = SchedulePreview.Create("0 0 7 ? * MON-FRI", CronFormat.Quartz, "Europe/Helsinki", Now);

        preview.Error.Should().BeNull();
        preview.Description.Should().Be("Every weekday at 07:00 (Europe/Helsinki)");
        preview.EverySecond.Should().BeFalse();
        preview.Runs.Should().HaveCount(SchedulePreview.RunCount);
        SchedulePreview.Format(preview.Runs[0]).Should().Be("2027-03-29T07:00:00+03:00");
        preview.AttributeCode.Should().Be("""[CronTrigger("0 0 7 ? * MON-FRI", TimeZone = "Europe/Helsinki")]""");
        preview.FluentCode.Should().Contain("""WithCronSchedule("0 0 7 ? * MON-FRI",""").And.Contain("""FindById("Europe/Helsinki")""");
    }

    [Test]
    public void AUnixExpressionIsShownInTheFormQuartzStores()
    {
        SchedulePreview preview = SchedulePreview.Create("15 10 * * 1-5", CronFormat.Unix, "UTC", Now);

        preview.Expression.Should().Be("0 15 10 ? * MON-FRI");
        preview.AttributeCode.Should().Contain("0 15 10 ? * MON-FRI");
    }

    [Test]
    public void AUnixExpressionReadAsQuartzSaysWhatToDo()
    {
        SchedulePreview preview = SchedulePreview.Create("15 10 * * 1-5", CronFormat.Quartz, "UTC", Now);

        preview.ErrorField.Should().Be("expression");
        preview.Error.Should().EndWith("choose Unix as the format.");
        preview.Runs.Should().BeEmpty();
    }

    [TestCase("0 0 25 * * ?", "UTC", "expression")]
    [TestCase("", "UTC", "expression")]
    [TestCase("0 H * * * ?", "UTC", "expression")]
    [TestCase("0 0 7 * * ?", "Europe/Nowhere", "timeZone")]
    [TestCase("0 0 7 * * ?", "", "timeZone")]
    public void AMistakeNamesTheFieldToCorrect(string expression, string timeZone, string field)
    {
        SchedulePreview preview = SchedulePreview.Create(expression, CronFormat.Quartz, timeZone, Now);

        preview.ErrorField.Should().Be(field);
        preview.Error.Should().NotBeNullOrWhiteSpace();
    }

    [Test]
    public void ARunInTheHourThatIsSkippedIsShownWhereItMoves()
    {
        SchedulePreview preview = SchedulePreview.Create("0 30 3 * * ?", CronFormat.Quartz, "Europe/Helsinki", Now);

        preview.ClockChange.Should().NotBeNull();
        preview.ClockChange!.Shift.Should().Be(TimeSpan.FromHours(1));
        SchedulePreview.Format(preview.ClockChange.At).Should().Be("2027-03-28T04:00:00+03:00");
        preview.ClockChange.Runs.Select(SchedulePreview.Format).Should().Equal(
            "2027-03-27T03:30:00+02:00",
            "2027-03-28T04:00:00+03:00",
            "2027-03-29T03:30:00+03:00",
            "2027-03-30T03:30:00+03:00");
    }

    [Test]
    public void AZoneWithoutClockChangesHasNone()
    {
        SchedulePreview.Create("0 0 7 * * ?", CronFormat.Quartz, "UTC", Now).ClockChange.Should().BeNull();
    }

    [Test]
    public void AScheduleThatIsOverHasNoRuns()
    {
        SchedulePreview preview = SchedulePreview.Create("0 0 7 * * ? 2020", CronFormat.Quartz, "Europe/Helsinki", Now);

        preview.Error.Should().BeNull();
        preview.Runs.Should().BeEmpty();
        preview.ClockChange.Should().BeNull();
    }

    [Test]
    public void EverySecondIsNoticed()
    {
        SchedulePreview.Create("* 0/5 * * * ?", CronFormat.Quartz, "UTC", Now).EverySecond.Should().BeTrue();
    }
}
