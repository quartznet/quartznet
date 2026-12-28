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

// Quartz.Tests.Unit compiles this file too, and has nullable off.
#nullable enable

using System.Globalization;

namespace Quartz.Documentation.Playground;

/// <summary>
/// What the "Try a schedule" page of the documentation shows for a cron expression: its meaning, its next runs, the
/// runs around the next change of the clocks, and the code that uses it. Quartz itself computes all of it.
/// </summary>
internal sealed class SchedulePreview
{
    internal const int RunCount = 10;

    /// <summary>Why there is no preview, or <see langword="null" />.</summary>
    public string? Error { get; private init; }

    /// <summary>What to correct: <c>expression</c> or <c>timeZone</c>.</summary>
    public string? ErrorField { get; private init; }

    /// <summary>The expression in the form Quartz stores.</summary>
    public string? Expression { get; private init; }

    public string? Description { get; private init; }

    /// <summary>The seconds are <c>*</c>, which is rarely meant.</summary>
    public bool EverySecond { get; private init; }

    public string? FluentCode { get; private init; }

    public string? AttributeCode { get; private init; }

    /// <summary>The next runs, on the clock of the time zone.</summary>
    public List<DateTimeOffset> Runs { get; private init; } = [];

    /// <summary>The next change of the clocks within a year, when the schedule still runs after it.</summary>
    public ClockChange? ClockChange { get; private init; }

    public static SchedulePreview Create(string text, CronFormat format, string timeZoneId, DateTimeOffset now)
    {
        TimeZoneInfo zone;
        try
        {
            zone = TimeZones.FindById(timeZoneId);
        }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException or ArgumentException)
        {
            return new SchedulePreview { Error = $"There is no time zone '{timeZoneId}'.", ErrorField = "timeZone" };
        }

        CronExpression expression;
        try
        {
            expression = CronExpression.Parse(text, format).WithTimeZone(zone);
        }
        catch (Exception e) when (e is FormatException or ArgumentException)
        {
            string error = e.Message;
            if (format == CronFormat.Quartz && CronExpression.TryParse(text, CronFormat.Unix, out _))
            {
                error += " It is a Unix expression: choose Unix as the format.";
            }

            return new SchedulePreview { Error = error, ErrorField = "expression" };
        }

        string quartz = expression.CronExpressionString;
        ITrigger trigger = TriggerBuilder.Create()
            .WithSchedule(CronScheduleBuilder.Create(expression))
            .Build();

        return new SchedulePreview
        {
            Expression = quartz,
            Description = trigger.DescribeSchedule(),
            EverySecond = quartz.StartsWith("* ", StringComparison.Ordinal),
            FluentCode = $"""
                .WithCronSchedule("{quartz}", schedule => schedule
                    .InTimeZone(TimeZones.FindById("{timeZoneId}")))
                """,
            AttributeCode = $"""[CronTrigger("{quartz}", TimeZone = "{timeZoneId}")]""",
            Runs = RunsAfter(expression, now, RunCount),
            ClockChange = FindClockChange(expression, now),
        };
    }

    /// <summary>A time as the page reads it: <c>2027-03-28T04:00:00+03:00</c>.</summary>
    public static string Format(DateTimeOffset time) => time.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);

    private static List<DateTimeOffset> RunsAfter(CronExpression expression, DateTimeOffset after, int count)
    {
        List<DateTimeOffset> runs = [];
        DateTimeOffset? next = expression.GetNextValidTimeAfter(after);
        while (next is not null && runs.Count < count)
        {
            runs.Add(TimeZoneInfo.ConvertTime(next.Value, expression.TimeZone));
            next = expression.GetNextValidTimeAfter(next.Value);
        }

        return runs;
    }

    private static ClockChange? FindClockChange(CronExpression expression, DateTimeOffset now)
    {
        TimeZoneInfo zone = expression.TimeZone;
        TimeSpan offset = zone.GetUtcOffset(now);
        for (int day = 1; day <= 366; day++)
        {
            DateTimeOffset after = now.AddDays(day);
            if (zone.GetUtcOffset(after) == offset)
            {
                continue;
            }

            DateTimeOffset before = after.AddDays(-1);
            while (after - before > TimeSpan.FromSeconds(1))
            {
                DateTimeOffset middle = before + (after - before) / 2;
                if (zone.GetUtcOffset(middle) == offset)
                {
                    before = middle;
                }
                else
                {
                    after = middle;
                }
            }

            // The change is at a whole minute, and `after` is less than a second past it.
            DateTimeOffset at = new(after.UtcTicks - after.UtcTicks % TimeSpan.TicksPerMinute, TimeSpan.Zero);
            List<DateTimeOffset> runs = RunsAfter(expression, at.AddTicks(-1), 3);
            if (runs.Count == 0)
            {
                return null;
            }

            if (expression.GetPreviousValidTimeBefore(at) is { } last && last > now)
            {
                runs.Insert(0, TimeZoneInfo.ConvertTime(last, zone));
            }

            return new ClockChange(TimeZoneInfo.ConvertTime(at, zone), zone.GetUtcOffset(at) - offset, runs);
        }

        return null;
    }
}

/// <summary>
/// A change of the clocks: when it is, how far they move, and the last run before it with the first ones after it.
/// </summary>
internal sealed record ClockChange(DateTimeOffset At, TimeSpan Shift, List<DateTimeOffset> Runs);
