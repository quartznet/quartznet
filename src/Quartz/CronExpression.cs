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

using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Text;
using System.Text.RegularExpressions;

using Quartz.Util;

namespace Quartz;

/// <summary>
/// Provides a parser and evaluator for unix-like cron expressions. Cron
/// expressions provide the ability to specify complex time combinations such as
/// &quot;At 8:00am every Monday through Friday&quot; or &quot;At 1:30am every
/// last Friday of the month&quot;.
/// </summary>
/// <remarks>
/// <para>
/// Cron expressions are comprised of 6 required fields and one optional field
/// separated by white space. The fields respectively are described as follows:
/// </para>
/// <table cellspacing="8">
/// <tr>
/// <th align="left">Field Name</th>
/// <th align="left"> </th>
/// <th align="left">Allowed Values</th>
/// <th align="left"> </th>
/// <th align="left">Allowed Special Characters</th>
/// </tr>
/// <tr>
/// <td align="left">Seconds</td>
/// <td align="left"> </td>
/// <td align="left">0-59</td>
/// <td align="left"> </td>
/// <td align="left">, - /// /</td>
/// </tr>
/// <tr>
/// <td align="left">Minutes</td>
/// <td align="left"> </td>
/// <td align="left">0-59</td>
/// <td align="left"> </td>
/// <td align="left">, - /// /</td>
/// </tr>
/// <tr>
/// <td align="left">Hours</td>
/// <td align="left"> </td>
/// <td align="left">0-23</td>
/// <td align="left"> </td>
/// <td align="left">, - /// /</td>
/// </tr>
/// <tr>
/// <td align="left">Day-of-month</td>
/// <td align="left"> </td>
/// <td align="left">1-31</td>
/// <td align="left"> </td>
/// <td align="left">, - /// ? / L W C</td>
/// </tr>
/// <tr>
/// <td align="left">Month</td>
/// <td align="left"> </td>
/// <td align="left">1-12 or JAN-DEC</td>
/// <td align="left"></td>
/// <td align="left">, - /// /</td>
/// </tr>
/// <tr>
/// <td align="left">Day-of-Week</td>
/// <td align="left"> </td>
/// <td align="left">1-7 or SUN-SAT</td>
/// <td align="left"></td>
/// <td align="left">, - /// ? / L #</td>
/// </tr>
/// <tr>
/// <td align="left">Year (Optional)</td>
/// <td align="left"> </td>
/// <td align="left">empty, 1970-(the current year plus 100)</td>
/// <td align="left"> </td>
/// <td align="left">, - /// /</td>
/// </tr>
/// </table>
/// <para>
/// The '*' character is used to specify all values. For example, &quot;*&quot;
/// in the minute field means &quot;every minute&quot;.
/// </para>
/// <para>
/// The '?' character is allowed for the day-of-month and day-of-week fields. It
/// is used to specify 'no specific value', and is a synonym for '*' there: both
/// say that the field names no days, so the other field decides. When both day
/// fields name days the expression fires on the union of the two, and when
/// neither does it fires every day.
/// </para>
/// <para>
/// The '-' character is used to specify ranges. For example &quot;10-12&quot; in
/// the hour field means &quot;the hours 10, 11 and 12&quot;.
/// </para>
/// <para>
/// The ',' character is used to specify additional values. For example
/// &quot;MON,WED,FRI&quot; in the day-of-week field means &quot;the days Monday,
/// Wednesday, and Friday&quot;.
/// </para>
/// <para>
/// The '/' character is used to specify increments. For example &quot;0/15&quot;
/// in the seconds field means &quot;the seconds 0, 15, 30, and 45&quot;. And
/// &quot;5/15&quot; in the seconds field means &quot;the seconds 5, 20, 35, and
/// 50&quot;.  Specifying '*' before the  '/' is equivalent to specifying 0 is
/// the value to start with. Essentially, for each field in the expression, there
/// is a set of numbers that can be turned on or off. For seconds and minutes,
/// the numbers range from 0 to 59. For hours 0 to 23, for days of the month 1 to
/// 31, and for months 1 to 12. The &quot;/&quot; character simply helps you turn
/// on every &quot;nth&quot; value in the given set. Thus, &quot;7/6&quot; in the
/// month field only turns on month &quot;7&quot;, it does NOT mean every 6th
/// month, please note that subtlety.
/// </para>
/// <para>
/// The 'L' character is allowed for the day-of-month and day-of-week fields.
/// This character is short-hand for &quot;last&quot;, but it has different
/// meaning in each of the two fields. For example, the value &quot;L&quot; in
/// the day-of-month field means &quot;the last day of the month&quot; - day 31
/// for January, day 28 for February on non-leap years. If used in the
/// day-of-week field by itself, it simply means &quot;7&quot; or
/// &quot;SAT&quot;. But if used in the day-of-week field after another value, it
/// means &quot;the last xxx day of the month&quot; - for example &quot;6L&quot;
/// means &quot;the last friday of the month&quot;. You can also specify an offset
/// from the last day of the month, such as "L-3" which would mean the third-to-last
/// day of the calendar month. <i>When using the 'L' option, it is important not to
/// specify lists, or ranges of values, as you'll get confusing/unexpected results.</i>
/// </para>
/// <para>
/// The 'W' character is allowed for the day-of-month field.  This character
/// is used to specify the weekday (Monday-Friday) nearest the given day.  As an
/// example, if you were to specify &quot;15W&quot; as the value for the
/// day-of-month field, the meaning is: &quot;the nearest weekday to the 15th of
/// the month&quot;. So if the 15th is a Saturday, the trigger will fire on
/// Friday the 14th. If the 15th is a Sunday, the trigger will fire on Monday the
/// 16th. If the 15th is a Tuesday, then it will fire on Tuesday the 15th.
/// However, if you specify &quot;1W&quot; as the value for day-of-month, and the
/// 1st is a Saturday, the trigger will fire on Monday the 3rd, as it will not
/// 'jump' over the boundary of a month's days.  The 'W' character can only be
/// specified when the day-of-month is a single day, not a range or list of days.
/// </para>
/// <para>
/// The 'L' and 'W' characters can also be combined for the day-of-month
/// expression to yield 'LW', which translates to &quot;last weekday of the
/// month&quot;.
/// </para>
/// <para>
/// The '#' character is allowed for the day-of-week field. This character is
/// used to specify &quot;the nth&quot; XXX day of the month. For example, the
/// value of &quot;6#3&quot; in the day-of-week field means the third Friday of
/// the month (day 6 = Friday and &quot;#3&quot; = the 3rd one in the month).
/// Other examples: &quot;2#1&quot; = the first Monday of the month and
/// &quot;4#5&quot; = the fifth Wednesday of the month. Note that if you specify
/// &quot;#5&quot; and there is not 5 of the given day-of-week in the month, then
/// no firing will occur that month. If the '#' character is used, there can
/// only be one expression in the day-of-week field (&quot;3#1,6#3&quot; is
/// not valid, since there are two expressions).
/// </para>
/// <para>
/// The legal characters and the names of months and days of the week are not
/// case-sensitive.
/// </para>
/// <para>
/// <b>NOTES:</b>
/// <ul>
/// <li>Support for specifying both a day-of-week and a day-of-month value is
/// not complete (you'll need to use the '?' character in one of these fields).
/// </li>
/// <li>Overflowing ranges are supported - that is, having a larger number on
/// the left-hand side than the right. You might do 22-2 to catch 10 o'clock
/// at night until 2 o'clock in the morning, or you might have NOV-FEB. It is
/// very important to note that overuse of overflowing ranges creates ranges
/// that don't make sense and no effort has been made to determine which
/// interpretation CronExpression chooses. An example would be
/// "0 0 14-6 ? * FRI-MON". </li>
/// </ul>
/// </para>
/// </remarks>
/// <author>Sharada Jambula</author>
/// <author>James House</author>
/// <author>Contributions from Mads Henderson</author>
/// <author>Refactoring from CronTrigger to CronExpression by Aaron Craven</author>
/// <author>Marko Lahma (.NET)</author>
[Serializable]
#if NET7_0_OR_GREATER
public sealed partial class CronExpression : ISerializable, IEquatable<CronExpression>, IParsable<CronExpression>
#else
// Quartz.Analyzers links this file into a netstandard2.0 assembly so that the compiler reads a cron
// literal with this parser rather than a second one. IParsable<T> is a static abstract interface
// member and cannot exist there; nothing on the parse path implements it, so the linked copy simply
// has one interface fewer. The net7.0-and-later branch above is what Quartz.dll compiles.
public sealed partial class CronExpression : ISerializable, IEquatable<CronExpression>
#endif
{
    private const string DayOfWeekRangeMessage =
        "Day-of-Week values must be between 1 and 7, with 1 = Sunday and 7 = Saturday. "
        + "Unix cron numbers days 0-6 starting at Sunday; use names (SUN, MON, ...) to stay unambiguous.";

    private TimeZoneInfo? timeZone;

    [NonSerialized] private readonly CronField seconds = [];
    [NonSerialized] private readonly CronField minutes = [];
    [NonSerialized] private readonly CronField hours = [];
    [NonSerialized] private readonly CronField daysOfMonth = [];
    [NonSerialized] private readonly CronField months = [];
    [NonSerialized] private readonly CronField daysOfWeek = [];
    [NonSerialized] private readonly CronField years = [];

    /// <summary>
    /// True when a second, minute or hour field uses a wildcard, step or range - the expression
    /// means "fire every interval" rather than "fire at this time of day". Set during parsing,
    /// never serialized (deserialization re-parses the expression string).
    /// </summary>
    [NonSerialized] private bool hasIntervalSemantics;

    internal bool HasIntervalSemantics => hasIntervalSemantics;

    /// <summary>
    /// Whether the seconds field is <c>*</c> while the minute or the hour field leaves a value out, as in
    /// <c>* */5 * ? * *</c>: every second of every fifth minute, where once every five minutes was almost
    /// certainly meant.
    /// </summary>
    /// <remarks>
    /// <para>
    /// QZ0007 asks this at build time and the scheduler asks it when such a trigger is scheduled.
    /// <c>Quartz.Analyzers</c> links this file, so the two cannot disagree about the shape.
    /// </para>
    /// <para>
    /// The seconds field is read for the wildcard marker, which only a written <c>*</c> stores. <c>0-59</c>
    /// and <c>*/1</c> store every second as values, and are how an author says every second on purpose.
    /// The minute and hour fields are read for coverage, so a field naming every value however it is
    /// spelled restricts nothing, and <c>* * * * * ?</c> is not the shape. A
    /// <see cref="CronFormat.Unix" /> expression is rewritten with a seconds field of <c>0</c>, so it never
    /// is.
    /// </para>
    /// </remarks>
    internal bool HasWildcardSecondsUnderRestrictedMinuteOrHour =>
        seconds.Contains(CronExpressionConstants.AllSpec)
        && (!minutes.CoversRange(0, 59) || !hours.CoversRange(0, 23));

    /// <summary>
    /// <paramref name="expression" /> with its first field, the seconds, replaced by <c>0</c>, and the
    /// other fields as written: what to write instead of an expression
    /// <see cref="HasWildcardSecondsUnderRestrictedMinuteOrHour" /> answers <see langword="true" /> for.
    /// </summary>
    internal static string WithSecondsAtZero(string expression)
    {
        string trimmed = expression.Trim();
        int end = trimmed.IndexOfAny(FieldSeparators);
        return end < 0 ? "0" : string.Concat("0", trimmed.Remove(0, end));
    }

    /// <summary>
    /// What separates two fields, as <see cref="BuildExpression" /> splits them.
    /// </summary>
    private static readonly char[] FieldSeparators = [' ', '\t'];

    /// <summary>
    /// Last day of week.
    /// </summary>
    [NonSerialized] private bool lastDayOfWeek;

    /// <summary>
    /// Nth day of the week.
    /// </summary>
    [NonSerialized] private int nthdayOfWeek;

    /// <summary>
    /// Nearest-weekday days ('nW', e.g. "15W"). Each entry resolves, per month, to
    /// the weekday nearest that day; tracked separately from the numeric day bits
    /// so each 'W' shifts its own day, not the smallest day in the field.
    /// </summary>
    [NonSerialized] private List<int>? nearestWeekdays;

    /// <summary>
    /// Last-day-of-month modifiers ('L', 'LW', 'L-n', 'L-nW', 'LW-n'). Each entry
    /// resolves, per month, to a concrete day that is OR'd into the day-of-month
    /// candidate mask. <see langword="null" /> until an 'L' modifier is parsed, so
    /// the common case stays allocation-free and on the bitmask fast path.
    /// </summary>
    [NonSerialized] private List<LastDaySpec>? lastDaySpecs;

    //e.g. LW L-0W L-4 L-12W LW-4 (out-of-range offsets are rejected in the 'L' parse)
#if NET7_0_OR_GREATER
    [GeneratedRegex("^L(-\\d+)?(W(-\\d+)?)?$", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 5000)]
    private static partial Regex LastDayExpression();
#else
    // The regex source generator declines a netstandard2.0 target, where Quartz.Analyzers links this
    // file, so the same pattern is built once at run time instead. Same pattern, same options, same
    // timeout - only the generator is missing.
    private static readonly Regex lastDayExpression = new Regex("^L(-\\d+)?(W(-\\d+)?)?$", RegexOptions.ExplicitCapture, TimeSpan.FromMilliseconds(5000));

    private static Regex LastDayExpression() => lastDayExpression;
#endif

    private const string HashInYearMessage = "H (hash) token is not supported in the year field.";

    // Field ranges for H (hash) token resolution: [min, max] indexed by field type (Second=0 through DayOfWeek=5)
    private static readonly int[] HashFieldMins = { 0, 0, 0, 1, 1, 1 };
    private static readonly int[] HashFieldMaxes = { 59, 59, 23, 31, 12, 7 };

    // Day-of-week names and RFC 5545 BYDAY codes, indexed by Quartz's 1-7 numbering (1 = Sunday).
    // The parser maps the other way, through GetDayOfWeekNumber. Error messages read both; the names
    // are also read by UnixCronRewriter, which renumbers crontab's 0-6 into them - hence internal, so
    // that there is one such table rather than two.
    internal static readonly string[] DayOfWeekNames = { "", "SUN", "MON", "TUE", "WED", "THU", "FRI", "SAT" };
    private static readonly string[] RecurrenceDayCodes = { "", "SU", "MO", "TU", "WE", "TH", "FR", "SA" };

    ///<summary>
    /// Constructs a new <see cref="CronExpressionString" /> based on the specified
    /// parameter.
    /// </summary>
    /// <remarks>
    /// An <c>@</c> macro - <c>@yearly</c>, <c>@annually</c>, <c>@monthly</c>, <c>@weekly</c>,
    /// <c>@daily</c>, <c>@midnight</c> or <c>@hourly</c> - is expanded here, which is what puts it
    /// behind every entry point that reads an expression string. The expansion is what
    /// <see cref="CronExpressionString" /> then holds, in the same way that it holds
    /// <c>MON-FRI</c> for a caller who wrote <c>mon-fri</c>.
    /// </remarks>
    /// <param name="cronExpression">String representation of the cron expression the new object should represent</param>
    /// <exception cref="ArgumentNullException"><paramref name="cronExpression"/> is <see langword="null" />.</exception>
    /// <exception cref="FormatException"><paramref name="cronExpression"/> is not a valid cron expression.</exception>
    /// <see cref="CronExpressionString" />
    public CronExpression(string cronExpression)
    {
        ArgumentNullException.ThrowIfNull(cronExpression);

        CronExpressionString = CronMacros.Expand(CultureInfo.InvariantCulture.TextInfo.ToUpper(cronExpression).Trim());
        BuildExpression(CronExpressionString);
    }

    /// <summary>
    /// Constructs a new <see cref="CronExpression" /> resolved in the given time zone.
    /// </summary>
    /// <param name="cronExpression">String representation of the cron expression the new object should represent</param>
    /// <param name="timeZone">The time zone the expression's times are resolved in;
    /// <see langword="null" /> means the system's local time zone.</param>
    public CronExpression(string cronExpression, TimeZoneInfo? timeZone) : this(cronExpression)
    {
        this.timeZone = timeZone;
    }

    private static int GetVersion(SerializationInfo info)
    {
        try
        {
            return info.GetInt32("version");
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>
    /// Serialization constructor.
    /// </summary>
    private CronExpression(SerializationInfo info, StreamingContext context)
    {
        var version = GetVersion(info);
        switch (version)
        {
            case 0:
                CronExpressionString = info.GetValue<string>("cronExpressionString")!;
                timeZone = info.GetValue<TimeZoneInfo>("timeZone")!;
                break;
            case 1:
                CronExpressionString = info.GetValue<string>("cronExpression")!;
                var timeZoneId = info.GetValue<string>("timeZoneId")!;
                if (!string.IsNullOrEmpty(timeZoneId))
                {
                    timeZone = TimeZones.FindById(timeZoneId);
                }

                break;
            default:
                CronThrow.NotSupportedException($"Unknown serialization version {version}");
                break;
        }

        BuildExpression(CronExpressionString);
    }

    /// <summary>
    /// Writes this expression's fields into a serialization payload.
    /// </summary>
    /// <param name="info">The payload being written.</param>
    /// <param name="context">The serialization context.</param>
    [System.Security.SecurityCritical]
    public void GetObjectData(SerializationInfo info, StreamingContext context)
    {
        info.AddValue("version", 1);
        info.AddValue("cronExpression", CronExpressionString);
        info.AddValue("timeZoneId", TimeZone.Id);
    }

    /// <summary>
    /// Indicates whether the given date satisfies the cron expression.
    /// </summary>
    /// <remarks>
    /// Note that  milliseconds are ignored, so two Dates falling on different milliseconds
    /// of the same second will always have the same result here.
    /// </remarks>
    /// <param name="dateUtc">The date to evaluate.</param>
    /// <returns>a boolean indicating whether the given date satisfies the cron expression</returns>
    public bool IsSatisfiedBy(DateTimeOffset dateUtc)
    {
        var withoutMilliseconds = new DateTimeOffset(dateUtc.Year, dateUtc.Month, dateUtc.Day, dateUtc.Hour, dateUtc.Minute, dateUtc.Second, dateUtc.Offset);
        var test = withoutMilliseconds.AddSeconds(-1);
        var timeAfter = GetTimeAfter(test);

        return timeAfter.HasValue
               && timeAfter.Value.Equals(withoutMilliseconds);
    }

    /// <summary>
    /// Returns the next date/time <i>after</i> the given date/time which
    /// satisfies the cron expression.
    /// </summary>
    /// <param name="date">the date/time at which to begin the search for the next valid date/time</param>
    /// <returns>the next valid date/time</returns>
    public DateTimeOffset? GetNextValidTimeAfter(DateTimeOffset date)
    {
        return GetTimeAfter(date);
    }

    /// <summary>
    /// Returns the next date/time <i>after</i> the given date/time which does
    /// <i>not</i> satisfy the expression.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The expression fires on whole seconds, so the answer is the first whole second at or after
    /// <paramref name="date" /> that it does not fire at. It is read off the expression's own field
    /// sets rather than walked to: the complement of a cron field is as enumerable as the field is,
    /// so a run of firing seconds is stepped over a minute, an hour, a day or a month at a time.
    /// </para>
    /// <para>
    /// An expression can fire at every second there is — <c>* * * * * ?</c> is the plain one — and
    /// then there is no such time to return. That answers <see langword="null" /> rather than walking a
    /// century, one second at a time, to the year the scheduler gives up looking for a fire in.
    /// </para>
    /// </remarks>
    /// <param name="date">the date/time at which to begin the search for the next invalid date/time</param>
    /// <returns>The first whole second at or after <paramref name="date" /> that this expression does not
    /// fire at, or <see langword="null" /> when it fires at every second through to the give-up year.</returns>
    public DateTimeOffset? GetNextInvalidTimeAfter(DateTimeOffset date)
    {
        // move back to the nearest second: the expression has no opinion about milliseconds
        DateTimeOffset cursor = CreateDateTimeWithoutMilliseconds(date);

        while (true)
        {
            DateTime wallClock = TimeZones.ConvertTime(cursor, TimeZone).DateTime;
            DateTime? firstNonMatching = FirstNonMatchingWallClock(wallClock);

            if (firstNonMatching is null)
            {
                // every clock reading from here to the give-up year names a fire
                return null;
            }

            if (firstNonMatching.Value == wallClock)
            {
                if (!FiresOnAReadingItDoesNotName(cursor, wallClock))
                {
                    return cursor;
                }

                cursor = cursor.AddSeconds(1);
                continue;
            }

            cursor = AdvanceWallClock(cursor, wallClock, (long) (firstNonMatching.Value - wallClock).TotalSeconds);
        }
    }

    /// <summary>
    /// Whether the expression fires at an instant whose clock reading its fields do not name, which is
    /// true of exactly one instant per spring-forward gap: the one the clocks moved to, which is where
    /// every reading the gap swallowed fires.
    /// </summary>
    /// <remarks>
    /// The guard is <see cref="GetTimeAfter" />'s own - a reading whose predecessor does not exist is a
    /// reading the clocks jumped to - so the two cannot disagree about which instant that is. Everywhere
    /// else a clock reading and an instant name each other, so the fields have already answered and
    /// there is nothing to walk.
    /// </remarks>
    private bool FiresOnAReadingItDoesNotName(DateTimeOffset cursor, DateTime wallClock)
    {
        if (!TimeZone.SupportsDaylightSavingTime
            || wallClock.Ticks < TimeSpan.TicksPerSecond
            || !TimeZone.IsInvalidTime(wallClock.AddSeconds(-1)))
        {
            return false;
        }

        return IsSatisfiedBy(cursor);
    }

    /// <summary>
    /// How far ahead a clock change is looked for before a long skip is trusted. Two hours covers
    /// every transition delta a zone has ever moved its clocks by.
    /// </summary>
    private const int ClockChangeProbeSeconds = 2 * 60 * 60;

    /// <summary>
    /// Advances <paramref name="cursor" /> by <paramref name="wallClockSeconds" /> of the zone's own
    /// clock, stopping short of a clock change rather than stepping over one.
    /// </summary>
    /// <remarks>
    /// Real time and the zone's clock advance together everywhere but at a daylight saving transition,
    /// where a fall-back replays a wall-clock hour that real time has already spent and a gap skips one
    /// it never spends. The run being stepped over is a run of clock <i>readings</i>, so a skip that
    /// crossed a transition could land past readings the replay makes current again. Each skip is
    /// therefore verified - the clock has to have advanced by exactly what was asked of it - and halved
    /// until it has, down to the single second that can skip nothing at all. The hour ahead is probed
    /// on its own first, because a fall-back that close replays readings from <i>before</i> the cursor,
    /// which a longer skip carrying the same offset at both ends would not otherwise notice.
    /// </remarks>
    /// <param name="cursor">The instant to advance from.</param>
    /// <param name="wallClock">The zone's clock reading at <paramref name="cursor" />.</param>
    /// <param name="wallClockSeconds">How far the clock should read ahead afterwards.</param>
    private DateTimeOffset AdvanceWallClock(DateTimeOffset cursor, DateTime wallClock, long wallClockSeconds)
    {
        if (wallClockSeconds <= 1 || !TimeZone.SupportsDaylightSavingTime)
        {
            return cursor.AddSeconds(wallClockSeconds);
        }

        long step = wallClockSeconds;

        if (step > ClockChangeProbeSeconds && WallClockAdvance(cursor, wallClock, ClockChangeProbeSeconds) != ClockChangeProbeSeconds)
        {
            step = ClockChangeProbeSeconds;
        }

        while (step > 1 && WallClockAdvance(cursor, wallClock, step) != step)
        {
            step /= 2;
        }

        return cursor.AddSeconds(step);
    }

    /// <summary>
    /// How far the zone's clock reads ahead of <paramref name="wallClock" /> after
    /// <paramref name="seconds" /> of real time.
    /// </summary>
    private long WallClockAdvance(DateTimeOffset cursor, DateTime wallClock, long seconds)
    {
        DateTime advanced = TimeZones.ConvertTime(cursor.AddSeconds(seconds), TimeZone).DateTime;
        return (long) (advanced - wallClock).TotalSeconds;
    }

    /// <summary>
    /// The earliest clock reading at or after <paramref name="from" /> whose fields this expression does
    /// not name, or <see langword="null" /> when it names every one of them through to
    /// <see cref="TriggerConstants.YearToGiveUpSchedulingAt" />.
    /// </summary>
    /// <remarks>
    /// This reads the field sets and knows nothing about time zones, which is what lets it answer in one
    /// step what a walk answers in a million: with a second the expression skips, the very next minute
    /// holds a reading it does not name, whatever the rest of the fields say; with every second named,
    /// only a minute it skips does, and so on up through hours, days, months and years. A reading a
    /// spring-forward gap swallowed is answered about as though it existed - the caller walks instants,
    /// and no instant carries one.
    /// </remarks>
    private DateTime? FirstNonMatchingWallClock(DateTime from)
    {
        if (from.Year > TriggerConstants.YearToGiveUpSchedulingAt || !MatchesWallClock(from))
        {
            return from;
        }

        bool everySecond = seconds.CoversRange(0, 59);
        bool everyMinute = minutes.CoversRange(0, 59);

        // the rest of this minute
        if (seconds.TryGetFirstMissingValue(from.Second + 1, 59, out int second))
        {
            return new DateTime(from.Year, from.Month, from.Day, from.Hour, from.Minute, second);
        }

        // the rest of this hour
        if (from.Minute < 59)
        {
            int minute = -1;
            if (!everySecond)
            {
                minute = from.Minute + 1;
            }
            else if (minutes.TryGetFirstMissingValue(from.Minute + 1, 59, out int nextMinute))
            {
                minute = nextMinute;
            }

            if (minute >= 0)
            {
                return new DateTime(from.Year, from.Month, from.Day, from.Hour, minute, FirstNonMatchingSecond(minute));
            }
        }

        // the rest of this day
        if (from.Hour < 23)
        {
            int hour = -1;
            if (!everySecond || !everyMinute)
            {
                hour = from.Hour + 1;
            }
            else if (hours.TryGetFirstMissingValue(from.Hour + 1, 23, out int nextHour))
            {
                hour = nextHour;
            }

            if (hour >= 0)
            {
                DateTime? insideTheDay = FirstNonMatchingInHour(from.Date, hour);
                if (insideTheDay is not null)
                {
                    return insideTheDay;
                }
            }
        }

        // and then whole days
        DateTime day = from.Date.AddDays(1);

        if (day.Year > TriggerConstants.YearToGiveUpSchedulingAt)
        {
            // nothing fires past the give-up year, so its first midnight is a reading that names no fire
            return day;
        }

        if (!DayMatches(day))
        {
            return day;
        }

        // a day the expression names holds an unnamed reading unless it names every second of the day,
        // in which case the search is over whole days from the one after it
        return FirstNonMatchingInDay(day) ?? FirstNonMatchingDay(day.AddDays(1));
    }

    /// <summary>
    /// The first day at or after <paramref name="from" /> that this expression names no time on, or
    /// <see langword="null" /> when it names every day through to the give-up year. Whole months are
    /// stepped over rather than walked when neither day field restricts.
    /// </summary>
    private DateTime? FirstNonMatchingDay(DateTime from)
    {
        int year = from.Year;
        int month = from.Month;
        int day = from.Day;
        bool everyDay = !IsRestrictedDayField(daysOfMonth) && !IsRestrictedDayField(daysOfWeek);

        while (year <= TriggerConstants.YearToGiveUpSchedulingAt)
        {
            if (!years.Contains(year) || !months.Contains(month))
            {
                return new DateTime(year, month, day);
            }

            if (!everyDay)
            {
                int lastDayOfMonth = GetLastDayOfMonth(month, year);
                for (int candidate = day; candidate <= lastDayOfMonth; candidate++)
                {
                    if (!DayOfMonthOrWeekMatches(new DateTime(year, month, candidate)))
                    {
                        return new DateTime(year, month, candidate);
                    }
                }
            }

            day = 1;
            month++;
            if (month > 12)
            {
                month = 1;
                year++;
            }
        }

        return null;
    }

    /// <summary>
    /// The earliest reading in <paramref name="day" /> this expression does not name, or
    /// <see langword="null" /> when it names every second of it. The day itself is assumed to be one
    /// the expression names.
    /// </summary>
    private DateTime? FirstNonMatchingInDay(DateTime day)
    {
        for (int hour = 0; hour <= 23; hour++)
        {
            DateTime? found = FirstNonMatchingInHour(day, hour);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>
    /// The earliest reading in one hour of <paramref name="day" /> this expression does not name, or
    /// <see langword="null" /> when it names every second of that hour.
    /// </summary>
    private DateTime? FirstNonMatchingInHour(DateTime day, int hour)
    {
        if (!hours.Contains(hour))
        {
            return new DateTime(day.Year, day.Month, day.Day, hour, 0, 0);
        }

        if (!seconds.CoversRange(0, 59))
        {
            // every minute of a named hour holds a second the expression skips, so its first minute does
            return new DateTime(day.Year, day.Month, day.Day, hour, 0, FirstNonMatchingSecond(0));
        }

        if (minutes.TryGetFirstMissingValue(0, 59, out int minute))
        {
            return new DateTime(day.Year, day.Month, day.Day, hour, minute, 0);
        }

        return null;
    }

    /// <summary>
    /// The first second of <paramref name="minute" /> this expression does not name. The caller reaches
    /// this only where one exists: either the minute names no fire at all, and so its first second does
    /// not, or the seconds field skips a value.
    /// </summary>
    private int FirstNonMatchingSecond(int minute)
    {
        if (!minutes.Contains(minute))
        {
            return 0;
        }

        seconds.TryGetFirstMissingValue(0, 59, out int second);
        return second;
    }

    /// <summary>
    /// Whether every field of this expression names the given clock reading. This is
    /// <see cref="IsSatisfiedBy" />'s answer everywhere a clock reading and an instant are the same
    /// thing, which is everywhere but the end of a spring-forward gap.
    /// </summary>
    private bool MatchesWallClock(DateTime wallClock)
    {
        return seconds.Contains(wallClock.Second)
               && minutes.Contains(wallClock.Minute)
               && hours.Contains(wallClock.Hour)
               && DayMatches(wallClock);
    }

    /// <summary>
    /// Whether the year, month and day fields all name the given date.
    /// </summary>
    private bool DayMatches(DateTime date)
    {
        return years.Contains(date.Year)
               && months.Contains(date.Month)
               && DayOfMonthOrWeekMatches(date);
    }

    /// <summary>
    /// Whether the two day fields name the given date, by the same rule
    /// <see cref="ProgressNextFireTimeDay" /> walks them with: a field that restricts nothing defers to
    /// the other, and two fields that both name days are unioned.
    /// </summary>
    private bool DayOfMonthOrWeekMatches(DateTime date)
    {
        bool dayOfMonthRestricted = IsRestrictedDayField(daysOfMonth);
        bool dayOfWeekRestricted = IsRestrictedDayField(daysOfWeek);

        if (!dayOfWeekRestricted)
        {
            return !dayOfMonthRestricted || DayOfMonthMatches(date);
        }

        if (!dayOfMonthRestricted)
        {
            return DayOfWeekMatches(date);
        }

        return DayOfMonthMatches(date) || DayOfWeekMatches(date);
    }

    /// <summary>
    /// Whether the day-of-month field names the given date, 'L' and 'W' modifiers resolved for its month.
    /// </summary>
    private bool DayOfMonthMatches(DateTime date)
    {
        if (lastDaySpecs is null && nearestWeekdays is null)
        {
            return daysOfMonth.Contains(date.Day);
        }

        uint dayMask = CalculateDaysOfMonth(date.Year, date.Month);
        return (dayMask & (1u << date.Day)) != 0;
    }

    /// <summary>
    /// Whether the day-of-week field names the given date, 'L' and '#' resolved for its month.
    /// </summary>
    private bool DayOfWeekMatches(DateTime date)
    {
        int dayOfWeek = (int) date.DayOfWeek + 1;

        if (lastDayOfWeek)
        {
            // 'nL': that day of the week, in the last week of the month that has one
            return dayOfWeek == daysOfWeek.Min && date.Day + 7 > GetLastDayOfMonth(date.Month, date.Year);
        }

        if (nthdayOfWeek != 0)
        {
            // 'n#m': that day of the week, in the mth week of the month
            return dayOfWeek == daysOfWeek.Min && (date.Day - 1) / 7 + 1 == nthdayOfWeek;
        }

        return daysOfWeek.Contains(dayOfWeek);
    }

    /// <summary>
    /// Gets the time zone the expression's times are resolved in. Defaults to the system's local
    /// time zone.
    /// </summary>
    /// <remarks>
    /// A <see cref="CronExpression" /> is immutable; use <see cref="WithTimeZone" /> to get a copy
    /// resolved in another time zone.
    /// </remarks>
    public TimeZoneInfo TimeZone => timeZone ?? TimeZoneInfo.Local;

    /// <summary>
    /// Whether this expression was given a time zone, rather than reading as the local one because it was
    /// given none. A cron trigger built from it states its zone only then.
    /// </summary>
    internal bool TimeZoneStated => timeZone is not null;

    /// <summary>
    /// Returns a copy of this expression resolved in the given time zone.
    /// </summary>
    /// <param name="timeZone">The time zone the copy's times are resolved in;
    /// <see langword="null" /> means the system's local time zone.</param>
    /// <returns>A new <see cref="CronExpression" /> with the same expression string, or this
    /// instance when the time zone would not change.</returns>
    public CronExpression WithTimeZone(TimeZoneInfo? timeZone)
    {
        if (Equals(this.timeZone, timeZone))
        {
            return this;
        }

        return new CronExpression(CronExpressionString, timeZone);
    }

    /// <summary>
    /// Returns the string representation of the <see cref="CronExpression" />
    /// </summary>
    /// <returns>The string representation of the <see cref="CronExpression" /></returns>
    public override string ToString()
    {
        return CronExpressionString;
    }

    /// <summary>
    /// Parses a cron expression string into a <see cref="CronExpression" />.
    /// </summary>
    /// <param name="cronExpression">String representation of the cron expression.</param>
    /// <returns>The parsed expression.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="cronExpression"/> is <see langword="null" />.</exception>
    /// <exception cref="FormatException"><paramref name="cronExpression"/> is not a valid cron expression.</exception>
    public static CronExpression Parse(string cronExpression)
    {
        ArgumentNullException.ThrowIfNull(cronExpression);
        return new CronExpression(cronExpression);
    }

    /// <summary>
    /// Attempts to parse a cron expression string into a <see cref="CronExpression" />.
    /// </summary>
    /// <param name="cronExpression">String representation of the cron expression; may be <see langword="null" />.</param>
    /// <param name="result">The parsed expression, or <see langword="null" /> when parsing failed.</param>
    /// <returns><see langword="true" /> when <paramref name="cronExpression"/> is a valid cron expression.</returns>
    public static bool TryParse([NotNullWhen(true)] string? cronExpression, [NotNullWhen(true)] out CronExpression? result)
    {
        if (cronExpression is null)
        {
            result = null;
            return false;
        }

        try
        {
            result = new CronExpression(cronExpression);
            return true;
        }
        catch (FormatException)
        {
            result = null;
            return false;
        }
    }

    /// <summary>
    /// Parses a cron expression string written in the given format into a <see cref="CronExpression" />.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="CronFormat.Unix" /> reads the five-field crontab form, whose day-of-week is numbered
    /// 0-7 with both 0 and 7 meaning Sunday. The result is an ordinary <see cref="CronExpression" />
    /// holding the canonical Quartz spelling of the same schedule, so <c>"30 4 * * 1"</c> becomes
    /// <c>"0 30 4 ? * MON"</c> and that is what <see cref="CronExpressionString" />, the dashboard and
    /// the database show. The format is not recorded anywhere and the original text is not recoverable.
    /// </para>
    /// <para>
    /// A time zone composes: <c>CronExpression.Parse(s, CronFormat.Unix).WithTimeZone(tz)</c>.
    /// </para>
    /// </remarks>
    /// <param name="cronExpression">String representation of the cron expression.</param>
    /// <param name="format">The dialect <paramref name="cronExpression"/> is written in.</param>
    /// <returns>The parsed expression.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="cronExpression"/> is <see langword="null" />.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="format"/> is not a cron format.</exception>
    /// <exception cref="FormatException"><paramref name="cronExpression"/> is not a valid cron expression in <paramref name="format"/>.</exception>
    public static CronExpression Parse(string cronExpression, CronFormat format)
    {
        ArgumentNullException.ThrowIfNull(cronExpression);
        return new CronExpression(ToQuartzForm(cronExpression, format));
    }

    /// <summary>
    /// Attempts to parse a cron expression string written in the given format into a
    /// <see cref="CronExpression" />.
    /// </summary>
    /// <param name="cronExpression">String representation of the cron expression; may be <see langword="null" />.</param>
    /// <param name="format">The dialect <paramref name="cronExpression"/> is written in.</param>
    /// <param name="result">The parsed expression, or <see langword="null" /> when parsing failed.</param>
    /// <returns>
    /// <see langword="true" /> when <paramref name="cronExpression"/> is a valid cron expression in
    /// <paramref name="format"/>. An undefined <paramref name="format"/> answers
    /// <see langword="false" /> as well: a <c>Try</c> that throws is a <c>Try</c> its caller has to
    /// wrap, which is the thing it exists to save them.
    /// </returns>
    /// <seealso cref="Parse(string, CronFormat)" />
    public static bool TryParse([NotNullWhen(true)] string? cronExpression, CronFormat format, [NotNullWhen(true)] out CronExpression? result)
    {
        if (cronExpression is null || !IsDefined(format))
        {
            result = null;
            return false;
        }

        try
        {
            result = new CronExpression(ToQuartzForm(cronExpression, format));
            return true;
        }
        catch (FormatException)
        {
            result = null;
            return false;
        }
    }

    /// <summary>
    /// Whether <paramref name="format"/> is one of the dialects <see cref="ToQuartzForm" /> reads.
    /// </summary>
    /// <remarks>
    /// Not <see cref="Enum.IsDefined{TEnum}(TEnum)" />: what matters is whether the rewriter has an
    /// arm for the value, so a member added to <see cref="CronFormat" /> without one is caught here
    /// rather than answering <see langword="true" /> and throwing from inside the <c>try</c>.
    /// </remarks>
    private static bool IsDefined(CronFormat format) => format is CronFormat.Quartz or CronFormat.Unix;

    /// <summary>
    /// Reads an expression written in <paramref name="format"/> as the Quartz expression that says the
    /// same thing. Only the string changes; nothing downstream of the parser knows about formats.
    /// </summary>
    internal static string ToQuartzForm(string cronExpression, CronFormat format)
    {
        switch (format)
        {
            case CronFormat.Quartz:
                return cronExpression;
            case CronFormat.Unix:
                return UnixCronRewriter.ToQuartz(cronExpression);
            default:
                CronThrow.ArgumentOutOfRangeException(nameof(format), $"'{format}' is not a cron format.");
                return cronExpression;
        }
    }

#if NET7_0_OR_GREATER
    static CronExpression IParsable<CronExpression>.Parse(string s, IFormatProvider? provider)
    {
        return Parse(s);
    }

    static bool IParsable<CronExpression>.TryParse(string? s, IFormatProvider? provider, [MaybeNullWhen(false)] out CronExpression result)
    {
        return TryParse(s, out result);
    }
#endif

    /// <summary>
    /// Parses a cron expression string whose <c>H</c> (hash) tokens are resolved against the given
    /// hash key. The key is typically the trigger or job name, so that every trigger written with the
    /// same expression lands on a different minute instead of all firing at once.
    /// </summary>
    /// <param name="cronExpression">Cron expression that may contain <c>H</c> tokens.</param>
    /// <param name="hashKey">A stable string key the hash values are derived from (e.g. the trigger name).</param>
    /// <returns>The parsed expression, with every <c>H</c> token resolved to a value.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="cronExpression"/> or <paramref name="hashKey"/> is <see langword="null" />.</exception>
    /// <exception cref="FormatException"><paramref name="cronExpression"/> is not a valid cron expression.</exception>
    /// <seealso cref="ResolveHash(string, string)" />
    public static CronExpression ParseWithHash(string cronExpression, string hashKey)
    {
        ArgumentNullException.ThrowIfNull(cronExpression);
        ArgumentNullException.ThrowIfNull(hashKey);
        return new CronExpression(ResolveHash(cronExpression, hashKey));
    }

    /// <summary>
    /// Parses a cron expression string written in the given format, whose <c>H</c> (hash) tokens are
    /// resolved against the given hash key.
    /// </summary>
    /// <remarks>
    /// The expression is read as the Quartz expression that says the same thing before its <c>H</c>
    /// tokens are resolved, so a token is hashed over the range the field has in Quartz — an <c>H</c>
    /// in a five-field day-of-week is spread over 1-7, not 0-7. What comes back is an ordinary
    /// <see cref="CronExpression" /> in the canonical Quartz spelling, as
    /// <see cref="Parse(string, CronFormat)" /> describes.
    /// </remarks>
    /// <param name="cronExpression">Cron expression that may contain <c>H</c> tokens.</param>
    /// <param name="format">The dialect <paramref name="cronExpression"/> is written in.</param>
    /// <param name="hashKey">A stable string key the hash values are derived from (e.g. the trigger name).</param>
    /// <returns>The parsed expression, with every <c>H</c> token resolved to a value.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="cronExpression"/> or <paramref name="hashKey"/> is <see langword="null" />.</exception>
    /// <exception cref="FormatException"><paramref name="cronExpression"/> is not a valid cron expression in <paramref name="format"/>.</exception>
    /// <seealso cref="ParseWithHash(string, string)" />
    public static CronExpression ParseWithHash(string cronExpression, CronFormat format, string hashKey)
    {
        ArgumentNullException.ThrowIfNull(cronExpression);
        ArgumentNullException.ThrowIfNull(hashKey);
        return new CronExpression(ResolveHash(ToQuartzForm(cronExpression, format), hashKey));
    }

    /// <summary>
    /// Parses a cron expression string whose <c>H</c> (hash) tokens are resolved against the given
    /// integer seed.
    /// </summary>
    /// <param name="cronExpression">Cron expression that may contain <c>H</c> tokens.</param>
    /// <param name="hashSeed">An integer seed the hash values are derived from.</param>
    /// <returns>The parsed expression, with every <c>H</c> token resolved to a value.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="cronExpression"/> is <see langword="null" />.</exception>
    /// <exception cref="FormatException"><paramref name="cronExpression"/> is not a valid cron expression.</exception>
    /// <seealso cref="ResolveHash(string, int)" />
    public static CronExpression ParseWithHash(string cronExpression, int hashSeed)
    {
        ArgumentNullException.ThrowIfNull(cronExpression);
        return new CronExpression(ResolveHash(cronExpression, hashSeed));
    }

    /// <summary>
    /// Parses a cron expression string written in the given format, whose <c>H</c> (hash) tokens are
    /// resolved against the given integer seed.
    /// </summary>
    /// <inheritdoc cref="ParseWithHash(string, CronFormat, string)" path="/remarks" />
    /// <param name="cronExpression">Cron expression that may contain <c>H</c> tokens.</param>
    /// <param name="format">The dialect <paramref name="cronExpression"/> is written in.</param>
    /// <param name="hashSeed">An integer seed the hash values are derived from.</param>
    /// <returns>The parsed expression, with every <c>H</c> token resolved to a value.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="cronExpression"/> is <see langword="null" />.</exception>
    /// <exception cref="FormatException"><paramref name="cronExpression"/> is not a valid cron expression in <paramref name="format"/>.</exception>
    /// <seealso cref="ParseWithHash(string, int)" />
    public static CronExpression ParseWithHash(string cronExpression, CronFormat format, int hashSeed)
    {
        ArgumentNullException.ThrowIfNull(cronExpression);
        return new CronExpression(ResolveHash(ToQuartzForm(cronExpression, format), hashSeed));
    }

    /// <summary>
    /// Attempts to parse a cron expression string whose <c>H</c> (hash) tokens are resolved against
    /// the given hash key.
    /// </summary>
    /// <remarks>
    /// An <c>H</c> token can be malformed in its own right — <c>H(0-60)</c> names a minute that does
    /// not exist — so the resolution is inside the attempt rather than ahead of it.
    /// </remarks>
    /// <param name="cronExpression">Cron expression that may contain <c>H</c> tokens; may be <see langword="null" />.</param>
    /// <param name="hashKey">A stable string key the hash values are derived from (e.g. the trigger name).</param>
    /// <param name="result">The parsed expression, or <see langword="null" /> when parsing failed.</param>
    /// <returns><see langword="true" /> when <paramref name="cronExpression"/> is a valid cron expression under <paramref name="hashKey"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="hashKey"/> is <see langword="null" />.</exception>
    public static bool TryParseWithHash([NotNullWhen(true)] string? cronExpression, string hashKey, [NotNullWhen(true)] out CronExpression? result)
    {
        ArgumentNullException.ThrowIfNull(hashKey);

        if (cronExpression is null)
        {
            result = null;
            return false;
        }

        try
        {
            result = new CronExpression(ResolveHash(cronExpression, hashKey));
            return true;
        }
        catch (FormatException)
        {
            result = null;
            return false;
        }
    }

    /// <summary>
    /// Attempts to parse a cron expression string written in the given format, whose <c>H</c> (hash)
    /// tokens are resolved against the given hash key.
    /// </summary>
    /// <inheritdoc cref="ParseWithHash(string, CronFormat, string)" path="/remarks" />
    /// <param name="cronExpression">Cron expression that may contain <c>H</c> tokens; may be <see langword="null" />.</param>
    /// <param name="format">The dialect <paramref name="cronExpression"/> is written in.</param>
    /// <param name="hashKey">A stable string key the hash values are derived from (e.g. the trigger name).</param>
    /// <param name="result">The parsed expression, or <see langword="null" /> when parsing failed.</param>
    /// <returns><see langword="true" /> when <paramref name="cronExpression"/> is a valid cron expression in <paramref name="format"/> under <paramref name="hashKey"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="hashKey"/> is <see langword="null" />.</exception>
    /// <seealso cref="TryParseWithHash(string?, string, out CronExpression?)" />
    public static bool TryParseWithHash([NotNullWhen(true)] string? cronExpression, CronFormat format, string hashKey, [NotNullWhen(true)] out CronExpression? result)
    {
        ArgumentNullException.ThrowIfNull(hashKey);

        if (cronExpression is null)
        {
            result = null;
            return false;
        }

        try
        {
            result = new CronExpression(ResolveHash(ToQuartzForm(cronExpression, format), hashKey));
            return true;
        }
        catch (FormatException)
        {
            result = null;
            return false;
        }
    }

    /// <summary>
    /// Resolves H (hash) tokens in a cron expression to deterministic numeric values
    /// based on the given hash key. The resulting expression is a standard cron expression
    /// with no H tokens.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The H symbol can be thought of as a deterministic value over a range, derived from
    /// a hash of the key. It produces stable scheduling that spreads load across time.
    /// </para>
    /// <para>Supported H token forms:</para>
    /// <list type="bullet">
    /// <item><description><c>H</c> — hash value within the full range of the field</description></item>
    /// <item><description><c>H(min-max)</c> — hash value within the specified range</description></item>
    /// <item><description><c>H/step</c> — hash-derived offset, then every step</description></item>
    /// <item><description><c>H(min-max)/step</c> — hash-derived offset in range, then every step</description></item>
    /// </list>
    /// <para>
    /// A leading <c>@</c> macro is expanded first, as the constructor expands it, so a macro means the
    /// same schedule here as everywhere else. A macro names a whole schedule and so carries no
    /// <c>H</c> token; it simply passes through with nothing to resolve.
    /// </para>
    /// </remarks>
    /// <param name="cronExpression">Cron expression that may contain H tokens</param>
    /// <param name="hashKey">A stable string key used to derive hash values (e.g., trigger name)</param>
    /// <returns>A standard cron expression string with all H tokens resolved to numeric values</returns>
    public static string ResolveHash(string cronExpression, string hashKey)
    {
        ArgumentNullException.ThrowIfNull(cronExpression);
        ArgumentNullException.ThrowIfNull(hashKey);

        return ResolveHashTokens(
            CronMacros.Expand(CultureInfo.InvariantCulture.TextInfo.ToUpper(cronExpression).Trim()),
            HashStringToSeed(hashKey));
    }

    /// <summary>
    /// Resolves H (hash) tokens in a cron expression to deterministic numeric values
    /// based on the given integer seed.
    /// </summary>
    /// <remarks>
    /// A leading <c>@</c> macro is expanded first, as the constructor expands it, so a macro means the
    /// same schedule here as everywhere else.
    /// </remarks>
    /// <param name="cronExpression">Cron expression that may contain H tokens</param>
    /// <param name="hashSeed">An integer seed used to derive hash values</param>
    /// <returns>A standard cron expression string with all H tokens resolved to numeric values</returns>
    public static string ResolveHash(string cronExpression, int hashSeed)
    {
        ArgumentNullException.ThrowIfNull(cronExpression);

        return ResolveHashTokens(
            CronMacros.Expand(CultureInfo.InvariantCulture.TextInfo.ToUpper(cronExpression).Trim()),
            hashSeed);
    }

    /// <summary>
    /// Checks whether the given cron expression string contains any H (hash) tokens.
    /// </summary>
    internal static bool ContainsHashToken(string cronExpression)
    {
        ReadOnlySpan<char> upper = CultureInfo.InvariantCulture.TextInfo.ToUpper(cronExpression);
        foreach (ReadOnlySpan<char> field in upper.SpanSplit(' ', '\t'))
        {
            if (field.IsEmpty)
            {
                continue;
            }
            foreach (ReadOnlySpan<char> token in field.SpanSplit(','))
            {
                if (!token.IsEmpty && token[0] == 'H')
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static string ResolveHashTokens(string upperExpression, int seed)
    {
        int[] fieldMins = HashFieldMins;
        int[] fieldMaxes = HashFieldMaxes;

        int fieldCount = 0;
        StringBuilder result = new StringBuilder();
        foreach (ReadOnlySpan<char> field in upperExpression.AsSpan().SpanSplit(' ', '\t'))
        {
            if (field.IsEmpty)
            {
                continue;
            }

            int fieldIndex = fieldCount++;
            if (fieldIndex > 0)
            {
                result.Append(' ');
            }

            // Year field: pass through but reject H
            if (fieldIndex == CronExpressionConstants.Year)
            {
                foreach (ReadOnlySpan<char> yt in field.SpanSplit(','))
                {
                    if (!yt.IsEmpty && yt[0] == 'H')
                    {
                        throw new FormatException(HashInYearMessage);
                    }
                }
                result.Append(field);
                continue;
            }

            // Fields 0-5: resolve H tokens
            if (fieldIndex < 6)
            {
                int fieldSeed = MixFieldSeed(seed, fieldIndex);
                int fieldMin = fieldMins[fieldIndex];
                int fieldMax = fieldMaxes[fieldIndex];

                bool first = true;
                foreach (ReadOnlySpan<char> token in field.SpanSplit(','))
                {
                    if (!first)
                    {
                        result.Append(',');
                    }
                    first = false;
                    ResolveFieldToken(token, fieldSeed, fieldMin, fieldMax, result);
                }
            }
            else
            {
                result.Append(field);
            }
        }

        if (fieldCount < 6 || fieldCount > 7)
        {
            string unixHint = fieldCount == 5
                ? $" A 5-field expression is the Unix/crontab form; Quartz cron puts seconds first. {FiveFieldAdvice(upperExpression)}"
                : "";
            throw new FormatException($"Invalid cron expression (expected 6-7 fields, got {fieldCount}): {upperExpression}.{unixHint}");
        }

        return result.ToString();
    }

    private static void ResolveFieldToken(ReadOnlySpan<char> token, int fieldSeed, int fieldMin, int fieldMax, StringBuilder result)
    {
        if (token.IsEmpty || token[0] != 'H')
        {
            result.Append(token);
            return;
        }

        int pos = 1;
        int rangeMin = fieldMin;
        int rangeMax = fieldMax;

        if (pos < token.Length && token[pos] == '(')
        {
            int closeParen = token.Slice(pos).IndexOf(')');
            if (closeParen < 0)
            {
                throw new FormatException($"Missing closing parenthesis in H token: {token.ToString()}");
            }
            closeParen += pos; // adjust to absolute position

            ReadOnlySpan<char> rangeSpan = token.Slice(pos + 1, closeParen - pos - 1);
            int dashIndex = rangeSpan.IndexOf('-');
            if (dashIndex < 0)
            {
                throw new FormatException($"Invalid range format in H token (expected min-max): {token.ToString()}");
            }

            if (!int.TryParse(rangeSpan.Slice(0, dashIndex), NumberStyles.Integer, CultureInfo.InvariantCulture, out rangeMin)
                || !int.TryParse(rangeSpan.Slice(dashIndex + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out rangeMax))
            {
                throw new FormatException($"Invalid numeric values in H range: {token.ToString()}");
            }

            if (rangeMin > rangeMax)
            {
                throw new FormatException($"Invalid range in H token (min > max): {token.ToString()}");
            }

            if (rangeMin < fieldMin || rangeMax > fieldMax)
            {
                throw new FormatException(
                    $"H range ({rangeMin}-{rangeMax}) exceeds field bounds ({fieldMin}-{fieldMax}): {token.ToString()}");
            }

            pos = closeParen + 1;
        }

        int step = 0;
        if (pos < token.Length && token[pos] == '/')
        {
            ReadOnlySpan<char> stepSpan = token.Slice(pos + 1);
            if (!int.TryParse(stepSpan, NumberStyles.Integer, CultureInfo.InvariantCulture, out step) || step <= 0)
            {
                throw new FormatException($"Invalid step value in H token: {token.ToString()}");
            }
            pos = token.Length;
        }

        if (pos < token.Length)
        {
            throw new FormatException($"Unexpected characters after H token: {token.ToString()}");
        }

        int range = rangeMax - rangeMin + 1;

        if (step > 0)
        {
            int effectiveStep = Math.Min(step, range);
            int offset = (fieldSeed & 0x7FFFFFFF) % effectiveStep;
            int startValue = rangeMin + offset;

            if (rangeMin == fieldMin && rangeMax == fieldMax)
            {
                result.Append(startValue);
                result.Append('/');
                result.Append(step);
                return;
            }

            result.Append(startValue);
            result.Append('-');
            result.Append(rangeMax);
            result.Append('/');
            result.Append(step);
            return;
        }

        int hashValue = (fieldSeed & 0x7FFFFFFF) % range + rangeMin;
        result.Append(hashValue);
    }

    /// <summary>
    /// Computes a deterministic hash seed from a string using FNV-1a 32-bit.
    /// Unlike <see cref="string.GetHashCode()"/>, this is deterministic across
    /// .NET runtimes and process restarts.
    /// </summary>
    internal static int HashStringToSeed(string key)
    {
        unchecked
        {
            uint hash = 2166136261;
            foreach (char c in key)
            {
                hash ^= c;
                hash *= 16777619;
            }
            return (int) (hash & 0x7FFFFFFF);
        }
    }

    private static int MixFieldSeed(int baseSeed, int fieldIndex)
    {
        unchecked
        {
            uint h = (uint) baseSeed + (uint) fieldIndex * 0x9E3779B9;
            h ^= h >> 16;
            h *= 0x85EBCA6B;
            h ^= h >> 13;
            h *= 0xC2B2AE35;
            h ^= h >> 16;
            return (int) (h & 0x7FFFFFFF);
        }
    }

    ////////////////////////////////////////////////////////////////////////////
    //
    // Expression Parsing Functions
    //
    ////////////////////////////////////////////////////////////////////////////

    /// <summary>
    /// Builds the expression.
    /// </summary>
    /// <param name="expression">The expression.</param>
    private void BuildExpression(string expression)
    {
        try
        {
            ClearExpressionFields();

            var exprOn = CronExpressionConstants.Second;

            int count = 0;
            foreach (var (expr, _) in expression.AsSpan().SpanSplit(' ', '\t'))
            {
                if (expr.IsEmpty)
                {
                    continue;
                }

                if (++count > 7)
                {
                    CronThrow.FormatException("Cron expression has too many fields.");
                }

                if (exprOn > CronExpressionConstants.Year)
                {
                    break;
                }

                // throw an exception if L is used with other days of the week
                if (exprOn == CronExpressionConstants.DayOfWeek && expr.IndexOf('L') != -1 && expr.Length > 1 && expr.IndexOf(',') >= 0)
                {
                    CronThrow.FormatException("Support for specifying 'L' with other days of the week is not implemented");
                }

                if (exprOn == CronExpressionConstants.DayOfWeek && expr.IndexOf('#') != -1 && expr.Slice(expr.IndexOf('#') + 1 + 1).IndexOf('#') != -1)
                {
                    CronThrow.FormatException("Support for specifying multiple \"nth\" days is not implemented.");
                }

                // '#' names one day's nth occurrence, and the evaluator reads the smallest day in the field
                // to find it, so 'MON,FRI#3' fired on the third Monday and never on a Friday at all
                if (exprOn == CronExpressionConstants.DayOfWeek && expr.IndexOf('#') != -1 && expr.IndexOf(',') >= 0)
                {
                    CronThrow.FormatException(
                        $"'#' applies to the whole day-of-week field, so it cannot appear beside other days: '{expr.ToString()}' would fire "
                        + "on the nth occurrence of one day and never on the others. Use one trigger per day, or drop the '#'.");
                }

                // A second, minute or hour field written as a wildcard, step or range expresses an
                // interval ("keep firing every ...") rather than a fixed time of day. The
                // distinction drives the fall-back behavior in GetTimeAfter: interval expressions
                // fire through both occurrences of the repeated wall-clock window, fixed times only
                // through the first. Plain values and comma lists of plain values stay fixed-time.
                if (exprOn <= CronExpressionConstants.Hour
                    && (expr.IndexOf('*') != -1 || expr.IndexOf('/') != -1 || expr.IndexOf('-') != -1))
                {
                    hasIntervalSemantics = true;
                }

                if (expr.IndexOf(',') != -1)
                {
                    foreach (var v in expr.SpanSplit(','))
                    {
                        StoreExpressionValues(0, v, exprOn);
                    }
                }
                else
                {
                    // simple field
                    StoreExpressionValues(0, expr, exprOn);
                }

                exprOn++;
            }

            if (exprOn <= CronExpressionConstants.DayOfWeek)
            {
                if (count == 5)
                {
                    CronThrow.FormatException(
                        $"Cron expression '{expression}' has 5 fields, which is the Unix/crontab form; Quartz cron has 6 or 7 fields with seconds first. "
                        + FiveFieldAdvice(expression));
                }

                CronThrow.FormatException(
                    $"Cron expression '{expression}' has {count} fields, but 6 or 7 are required: "
                    + "seconds, minutes, hours, day-of-month, month, day-of-week, and optionally year.");
            }

            if (exprOn <= CronExpressionConstants.Year)
            {
                StoreExpressionValues(0, "*".AsSpan(), CronExpressionConstants.Year);
            }
        }
        catch (FormatException)
        {
            throw;
        }
        catch (Exception e)
        {
            CronThrow.FormatException($"Illegal cron expression format ({e.Message})", e);
        }
    }

    private void ClearExpressionFields()
    {
        seconds.Clear();
        minutes.Clear();
        hours.Clear();
        daysOfMonth.Clear();
        months.Clear();
        daysOfWeek.Clear();
        years.Clear();
        lastDaySpecs = null;
        nearestWeekdays = null;
        hasIntervalSemantics = false;
    }

    /// <summary>
    /// Stores a '?' day field. '?' says "no opinion about this field", which is what '*' says too, so
    /// the two are stored as the same thing: the wildcard. That makes '?' walkable — a field stored as
    /// the '?' sentinel has no values to advance through — and it makes '? * ?' mean every day rather
    /// than being a spelling the parser refuses. '?' remains legal only in the two day fields.
    /// </summary>
    private void StoreExpressionQuestionMark(int type, ReadOnlySpan<char> s, int i)
    {
        i++;
        if (i + 1 <= s.Length && !char.IsWhiteSpace(s[i]))
        {
            CronThrow.FormatException("Illegal character after '?': " + s[i]);
        }

        if (type != CronExpressionConstants.DayOfWeek && type != CronExpressionConstants.DayOfMonth)
        {
            CronThrow.FormatException("'?' can only be specified for Day-of-Month or Day-of-Week.");
        }

        AddToSet(CronExpressionConstants.AllSpec, -1, 0, type);
    }

    private void StoreExpressionStarOrSlash(int type, ReadOnlySpan<char> s, int i)
    {
        var c = s[i];
        var incr = 0;
        var startsWithAsterisk = c == '*';
        if (startsWithAsterisk && i + 1 >= s.Length)
        {
            AddToSet(CronExpressionConstants.AllSpec, -1, incr, type);
            return;
        }

        if (c == '/' && (i + 1 >= s.Length || char.IsWhiteSpace(s[i + 1])))
        {
            CronThrow.FormatException("'/' must be followed by an integer.");
        }

        if (startsWithAsterisk)
        {
            i++;
        }

        c = s[i];
        if (c == '/')
        {
            // is an increment specified?
            i++;
            if (i >= s.Length)
            {
                CronThrow.FormatException("Unexpected end of string.");
            }

            incr = CronExpression.GetNumericValue(s, i);
            CheckIncrementRange(incr, type);
        }
        else
        {
            if (startsWithAsterisk)
            {
                CronThrow.FormatException("Illegal characters after asterisk: " + s.ToString());
            }

            incr = 1;
        }

        AddToSet(CronExpressionConstants.AllSpec, -1, incr, type);
    }

    private void StoreExpressionL(int type, ReadOnlySpan<char> s, int i)
    {
        i++;
        switch (type)
        {
            case CronExpressionConstants.DayOfMonth:
            {
                var offset = 0;
                var weekday = false;
                var weekdayOffset = 0;
                if (s.Length > i)
                {
                    var c = s[i];
                    if (c == '-')
                    {
                        (offset, i) = GetValue(0, s, i + 1);
                        if (offset > 30)
                        {
                            CronThrow.FormatException("Offset from last day must be <= 30");
                        }
                    }

                    if (s.Length > i && s[i] == 'W')
                    {
                        weekday = true;
                        i++;
                        // optional trailing weekday offset, e.g. 'LW-2' / 'L-1W-2'
                        if (s.Length > i && s[i] == '-')
                        {
                            (weekdayOffset, i) = GetValue(0, s, i + 1);
                            if (weekdayOffset > 30)
                            {
                                CronThrow.FormatException("Offset from last weekday must be <= 30");
                            }
                        }
                    }
                }

                (lastDaySpecs ??= []).Add(new LastDaySpec(offset, weekday, weekdayOffset));
                break;
            }

            case CronExpressionConstants.DayOfWeek:
                // The 'L(-n)?(W(-n)?)?' shapes all reach here, but only a bare 'L' means anything in this
                // field; the rest used to be read and thrown away, so '? * L-3' quietly meant every Saturday.
                if (s.Length > i)
                {
                    CronThrow.FormatException(
                        $"'{s.ToString()}' is not valid in the day-of-week field. There, 'L' on its own means Saturday; the '-n' offset "
                        + $"and the 'W' (nearest weekday) forms belong to day-of-month. Write '{s.ToString()}' in the day-of-month field, "
                        + "where the end of the month is what those forms count from, or '6L' (or 'FRIL') for the last Friday of the month.");
                }

                AddToSet(7, 7, 0, type);
                break;
            default:
                CronThrow.FormatException($"'L' option is not valid here. (pos={i})");
                break;
        }
    }

    private void StoreExpressionNumeric(int type, ReadOnlySpan<char> s, int i)
    {
        // test fast case
        if (int.TryParse(s, out var temp))
        {
            AddToSet(temp, -1, -1, type);
            return;
        }

        var c = s[i];
        var val = ToInt32(c);
        i++;
        if (i >= s.Length)
        {
            AddToSet(val, -1, -1, type);
        }
        else
        {
            c = s[i];
            if (char.IsDigit(c))
            {
                (val, i) = GetValue(val, s, i);
            }

            CheckNext(i, s, val, type);
        }
    }

    private void StoreExpressionGeneralValue(int type, ReadOnlySpan<char> s, int i)
    {
        // Whatever resolves an 'H' does so before the parser runs, so one that gets here came without a key.
        if (s[i] == 'H')
        {
            CronThrow.FormatException(type == CronExpressionConstants.Year
                ? HashInYearMessage
                : $"'{s.ToString()}' is an H (hash) token, which stands for a value computed from a key, and no key was given. "
                  + "Use CronExpression.ParseWithHash(expression, key), or pass the string to WithCronSchedule, which uses the trigger's key.");
        }

        var incr = 0;
        var start = i;
        var sub = NameAt(s, i);
        int sval;
        var eval = -1;
        if (type == CronExpressionConstants.Month)
        {
            sval = CronExpression.GetMonthNumber(sub) + 1;
            if (sval <= 0)
            {
                // A day name in the month field is nearly always a five-field crontab line: crontab's
                // fifth field is day-of-week and Quartz's fifth is month, so the two land on top of each
                // other and the field is rejected before anything counts the fields. Say so here, or the
                // count message below - which is the one that explains the dialect - is never reached.
                if (GetDayOfWeekNumber(sub) >= 0)
                {
                    CronThrow.FormatException(
                        $"Invalid Month value: '{sub.ToString()}' names a day of the week, and this is the month field. "
                        + "That is usually a 5-field Unix/crontab expression; Quartz cron has 6 or 7 fields with seconds first. "
                        + "Prepend a seconds field, or read the expression as written with CronExpression.Parse(expression, CronFormat.Unix).");
                }

                CronThrow.FormatException($"Invalid Month value: '{sub.ToString()}'");
            }

            if (s.Length > i + 3)
            {
                if (s[i + 3] == '-')
                {
                    i += 4;
                    sub = NameAt(s, i);
                    eval = GetMonthNumber(sub) + 1;
                    if (eval <= 0)
                    {
                        CronThrow.FormatException($"Invalid Month value: '{sub.ToString()}'");
                    }
                }

                // 'JAN/2' is '1/2' and 'JAN-JUN/2' is '1-6/2', read by the code that reads the numbers. A month name
                // takes a step as a day name does below; the step used to be read past and dropped, so 'JAN/2' was
                // January alone and 'JAN-JUN/2' all six months.
                if (s.Length > i + 3 && s[i + 3] == '/')
                {
                    if (eval == -1)
                    {
                        HandleSlashOption(s, sval, type, i + 3, -1);
                    }
                    else
                    {
                        HandleRangeStep(s, sval, eval, type, i + 3);
                    }

                    return;
                }

                // Anything else after the name or the range used to be read past and dropped: 'JANUARY' was January
                // only because its first three letters are, and 'JANUARY-JUNE' was January alone.
                if (s.Length > i + 3)
                {
                    CronThrow.FormatException(StrayAfterNameMessage(s.Slice(start), s[i + 3], "month", eval == -1 ? "name" : "range", s.Slice(start, i + 3 - start)));
                }
            }
        }
        else if (type == CronExpressionConstants.DayOfWeek)
        {
            sval = GetDayOfWeekNumber(sub);
            if (sval < 0)
            {
                CronThrow.FormatException($"Invalid Day-of-Week value: '{sub.ToString()}'");
            }

            if (s.Length > i + 3)
            {
                var c = s[i + 3];
                switch (c)
                {
                    case '-':
                        i += 4;
                        sub = NameAt(s, i);
                        eval = GetDayOfWeekNumber(sub);
                        if (eval < 0)
                        {
                            CronThrow.FormatException($"Invalid Day-of-Week value: '{sub.ToString()}'");
                        }

                        // 'MON-FRI/2' is '2-6/2'. The two spellings stay in lockstep, so a step is read
                        // here for the same reason HandleDashOption reads one after a numeric range.
                        if (s.Length > i + 3 && s[i + 3] == '/')
                        {
                            CheckTextualDayOfWeekStep(s.Slice(i, 3), eval, s.Slice(i + 4));
                            HandleSlashOption(s, sval, type, i + 3, eval);
                            return;
                        }

                        // Anything else after the range used to be read past and dropped: 'MON-FRIDAY' was 'MON-FRI'.
                        if (s.Length > i + 3)
                        {
                            CronThrow.FormatException(StrayAfterNameMessage(s.Slice(start), s[i + 3], "day-of-week", "range", s.Slice(start, i + 3 - start)));
                        }

                        break;
                    case '#':
                        try
                        {
                            i += 4;
                            nthdayOfWeek = ToInt32(s.Slice(i));
                            if (nthdayOfWeek is < 1 or > 5)
                            {
                                CronThrow.FormatException("nthdayOfWeek is < 1 or > 5");
                            }
                        }
                        catch (Exception)
                        {
                            CronThrow.FormatException("A numeric value between 1 and 5 must follow the '#' option");
                        }

                        break;
                    case '/':
                        // 'MON/2' is '2/2': the same step through the week, spelled with a name.
                        CheckTextualDayOfWeekStep(sub, sval, s.Slice(i + 4));
                        HandleSlashOption(s, sval, type, i + 3, -1);
                        return;
                    case 'L':
                        lastDayOfWeek = true;
                        break;
                    default:
                        CronThrow.FormatException(AbbreviatedNames(s.Slice(start)) is { } abbreviated
                            ? FullNameMessage(s.Slice(start), "day", abbreviated)
                            : $"Illegal characters for this position: '{sub.ToString()}'");
                        break;
                }
            }
        }
        else
        {
            CronThrow.FormatException($"Illegal characters for this position: '{sub.ToString()}'");
            return;
        }

        if (eval != -1)
        {
            incr = 1;
        }

        AddToSet(sval, eval, incr, type);
    }

    /// <summary>
    /// The three letters a month or day name takes, or what is left when there are fewer: that is no name
    /// either, and the caller refuses it by naming it.
    /// </summary>
    private static ReadOnlySpan<char> NameAt(ReadOnlySpan<char> s, int i) => s.Slice(i, Math.Min(3, s.Length - i));

    private void StoreExpressionValues(int pos, ReadOnlySpan<char> s, int type)
    {
        var i = pos;
        if (i < s.Length && char.IsWhiteSpace(s[i]))
        {
            i = SkipWhiteSpace(pos, s);
        }

        if (i >= s.Length)
        {
            return;
        }

        switch (s[i])
        {
            case >= 'A' and <= 'Z' when !LastDayExpression().IsMatch(s.ToString()):
                StoreExpressionGeneralValue(type, s, i);
                break;

            case '?':
                StoreExpressionQuestionMark(type, s, i);
                break;

            case '*':
            case '/':
                StoreExpressionStarOrSlash(type, s, i);
                break;

            case 'L':
                StoreExpressionL(type, s, i);
                break;

            case >= '0' and <= '9':
                StoreExpressionNumeric(type, s, i);
                break;
            default:
                CronThrow.FormatException($"Unexpected character: {s[i]}");
                break;
        }
    }

    // ReSharper disable once UnusedParameter.Local
    private static void CheckIncrementRange(int incr, int type)
    {
        // AddToSet reads a non-positive increment as "this is a plain value", which is what its internal
        // callers mean by it - but written down, '*/0' asked for a step and got a wildcard instead.
        if (incr < 1)
        {
            CronThrow.FormatException("A step of 0 is not a step: '*/0' would advance by nothing. Use '*' for every value, or a step of 1 or more.");
        }

        switch (type)
        {
            case CronExpressionConstants.Second or CronExpressionConstants.Minute when incr > 59:
                CronThrow.FormatException($"Increment > 59 : {incr}");
                break;
            case CronExpressionConstants.Hour when incr > 23:
                CronThrow.FormatException($"Increment > 23 : {incr}");
                break;
            case CronExpressionConstants.DayOfMonth when incr > 31:
                CronThrow.FormatException($"Increment > 31 : {incr}");
                break;
            case CronExpressionConstants.DayOfWeek when incr > 7:
                CronThrow.FormatException($"Increment > 7 : {incr}");
                break;
            case CronExpressionConstants.Month when incr > 12:
                CronThrow.FormatException($"Increment > 12 : {incr}");
                break;
        }
    }

    private void CheckNext(int pos, ReadOnlySpan<char> s, int val, int type)
    {
        if (pos >= s.Length)
        {
            AddToSet(val, -1, -1, type);
            return;
        }

        switch (s[pos])
        {
            case 'L':
                HandleLOption(val, type, pos);
                return;

            case 'W':
                HandleWOption(val, type, pos);
                return;

            case '#':
                HandleHashOption(s, val, type, pos);
                return;

            case 'C':
                CronThrow.FormatException(
                    $"'C' (calendar) is not supported. It was never implemented - '{val}C' behaved exactly like '{val}' - so remove it. "
                    + "To skip days a calendar excludes, attach the calendar to the trigger with .WithCalendarName(name).");
                return;

            case '-':
                HandleDashOption(s, val, type, pos);
                return;

            case '/':
                HandleSlashOption(s, val, type, pos, -1);
                return;

            default:
                if (!char.IsWhiteSpace(s[pos]))
                {
                    CronThrow.FormatException($"Illegal character after value: '{s[pos]}'");
                }

                AddToSet(val, -1, 0, type);
                return;
        }
    }

    private void HandleSlashOption(ReadOnlySpan<char> s, int val, int type, int i, int end)
    {
        if (i + 1 >= s.Length || char.IsWhiteSpace(s[i + 1]))
        {
            CronThrow.FormatException("\'/\' must be followed by an integer.");
        }

        i++;
        var c = s[i];
        var v2 = ToInt32(c);
        i++;
        if (i >= s.Length)
        {
            CheckIncrementRange(v2, type);
            AddToSet(val, end, v2, type);
            return;
        }

        c = s[i];
        if (char.IsDigit(c))
        {
            var (v3, next) = GetValue(v2, s, i);

            // What follows a step of two digits or more used to be dropped, where one digit already refused it:
            // '1/12X' was '1/12'.
            if (next < s.Length)
            {
                CronThrow.FormatException($"Unexpected character '{s[next]}' after '/'");
            }

            CheckIncrementRange(v3, type);
            AddToSet(val, end, v3, type);
            return;
        }

        CronThrow.FormatException($"Unexpected character '{c}' after '/'");
    }

    private void HandleDashOption(ReadOnlySpan<char> s, int val, int type, int i)
    {
        i++;
        var c = s[i];
        var v = ToInt32(c);
        var end = v;
        i++;
        if (i >= s.Length)
        {
            AddToSet(val, end, 1, type);
            return;
        }

        c = s[i];
        if (char.IsDigit(c))
        {
            (end, i) = GetValue(v, s, i);
        }

        if (i < s.Length && s[i] == '/')
        {
            HandleRangeStep(s, val, end, type, i);
            return;
        }

        CheckNothingFollowsRange(s, i, val, end);
        AddToSet(val, end, 1, type);
    }

    /// <summary>
    /// Reads the step after a range, from the <c>/</c> at <paramref name="i" />: <c>1-6/2</c>, and
    /// <c>JAN-JUN/2</c>, which is the same range spelled with month names and has to read the same way.
    /// </summary>
    private void HandleRangeStep(ReadOnlySpan<char> s, int val, int end, int type, int i)
    {
        i++;
        if (i >= s.Length || char.IsWhiteSpace(s[i]))
        {
            CronThrow.FormatException("'/' must be followed by an integer.");
        }

        var incr = ToInt32(s[i]);
        i++;
        if (i < s.Length && char.IsDigit(s[i]))
        {
            (incr, i) = GetValue(incr, s, i);
        }

        // The step of a range was never range-checked, so '0-10/120' parsed where '0/120' threw.
        CheckIncrementRange(incr, type);
        CheckNothingFollowsRange(s, i, val, end);
        AddToSet(val, end, incr, type);
    }

    /// <summary>
    /// Rejects anything left over after a range. The range parser used to stop reading and drop the
    /// remainder, so '1-5W' silently meant '1-5' - an expression that says one thing and does another.
    /// </summary>
    private static void CheckNothingFollowsRange(ReadOnlySpan<char> s, int i, int val, int end)
    {
        if (i >= s.Length || char.IsWhiteSpace(s[i]))
        {
            return;
        }

        if (s[i] == 'W')
        {
            CronThrow.FormatException(
                $"Unexpected character 'W' after the range '{val}-{end}'. The 'W' option shifts a single day-of-month to its nearest "
                + $"weekday, so it cannot follow a range - write '{NearestWeekdayList(val, end)}' for that, or drop the 'W' to fire on "
                + $"days {val} through {end}.");
        }

        CronThrow.FormatException($"Unexpected character '{s[i]}' after the range '{val}-{end}'.");
    }

    /// <summary>
    /// The month and day names written out longer than the three letters the parser reads, with the three
    /// letters each stands for. <c>MAY</c> is already three.
    /// </summary>
    private static readonly Dictionary<string, string> LongNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["JANUARY"] = "JAN",
        ["FEBRUARY"] = "FEB",
        ["MARCH"] = "MAR",
        ["APRIL"] = "APR",
        ["JUNE"] = "JUN",
        ["JULY"] = "JUL",
        ["AUGUST"] = "AUG",
        ["SEPT"] = "SEP",
        ["SEPTEMBER"] = "SEP",
        ["OCTOBER"] = "OCT",
        ["NOVEMBER"] = "NOV",
        ["DECEMBER"] = "DEC",
        ["SUNDAY"] = "SUN",
        ["MONDAY"] = "MON",
        ["TUES"] = "TUE",
        ["TUESDAY"] = "TUE",
        ["WEDNESDAY"] = "WED",
        ["THUR"] = "THU",
        ["THURS"] = "THU",
        ["THURSDAY"] = "THU",
        ["FRIDAY"] = "FRI",
        ["SATURDAY"] = "SAT",
    };

    /// <summary>
    /// The rejection of what follows a month or day name, or a range of them, past what the parser reads. The
    /// parser used to stop reading and drop the rest, so <c>JANUARY-JUNE</c> was January alone. A name written
    /// out in full is the common case, and is answered with the expression the author meant.
    /// </summary>
    /// <param name="token">The whole value, from the first name on.</param>
    /// <param name="stray">The first character the parser did not read.</param>
    /// <param name="field"><c>month</c> or <c>day-of-week</c>.</param>
    /// <param name="what"><c>name</c> or <c>range</c>.</param>
    /// <param name="read">What the parser read, such as <c>JAN</c> or <c>JAN-JUN</c>.</param>
    private static string StrayAfterNameMessage(ReadOnlySpan<char> token, char stray, string field, string what, ReadOnlySpan<char> read)
    {
        if (AbbreviatedNames(token) is { } abbreviated)
        {
            return FullNameMessage(token, field == "month" ? "month" : "day", abbreviated);
        }

        string allowed = what == "name"
            ? "'-' and another name, or '/' and a step"
            : "'/' and a step";
        return $"Unexpected character '{stray}' after the {field} {what} '{read.ToString()}'. A {field} {what} may be followed only by {allowed}.";
    }

    /// <summary>
    /// The rejection of a month or day name written out longer than its three letters.
    /// </summary>
    private static string FullNameMessage(ReadOnlySpan<char> token, string kind, string abbreviated)
    {
        return $"'{token.ToString()}' spells a {kind} name out in full, and a {kind} is named by its first three letters: write '{abbreviated}'.";
    }

    /// <summary>
    /// <paramref name="token" /> with every month or day name written out longer than three letters replaced by
    /// the three it stands for, or <see langword="null" /> when it has none.
    /// </summary>
    private static string? AbbreviatedNames(ReadOnlySpan<char> token)
    {
        StringBuilder builder = new StringBuilder(token.Length);
        bool replaced = false;
        int i = 0;
        while (i < token.Length)
        {
            if (!char.IsLetter(token[i]))
            {
                builder.Append(token[i]);
                i++;
                continue;
            }

            int wordStart = i;
            while (i < token.Length && char.IsLetter(token[i]))
            {
                i++;
            }

            string word = token.Slice(wordStart, i - wordStart).ToString();
            if (LongNames.TryGetValue(word, out string? abbreviation))
            {
                builder.Append(abbreviation);
                replaced = true;
            }
            else
            {
                builder.Append(word);
            }
        }

        return replaced ? builder.ToString() : null;
    }

    /// <summary>
    /// Spells out the per-day 'W' list a range with a 'W' on it was probably reaching for, abbreviating
    /// once the list would be longer than the sentence containing it.
    /// </summary>
    private static string NearestWeekdayList(int val, int end)
    {
        if (end < val || end - val > 6)
        {
            return $"{val}W,{val + 1}W,...,{end}W";
        }

        StringBuilder builder = new StringBuilder();
        for (int day = val; day <= end; day++)
        {
            if (builder.Length > 0)
            {
                builder.Append(',');
            }

            builder.Append(day).Append('W');
        }

        return builder.ToString();
    }

    private void HandleHashOption(ReadOnlySpan<char> s, int val, int type, int i)
    {
        var pos = i;
        if (type != CronExpressionConstants.DayOfWeek)
        {
            CronThrow.FormatException($"'#' option is not valid here. (pos={i})");
        }
        i++;
        try
        {
            nthdayOfWeek = ToInt32(s.Slice(i));
            if (nthdayOfWeek is < 1 or > 5)
            {
                CronThrow.FormatException("nthdayOfWeek is < 1 or > 5");
            }

            // check first char is numeric and is a valid Day of week (1-7)
            if (int.TryParse(s.Slice(0, pos), out val))
            {
                if (val is < 1 or > 7)
                {
                    CronThrow.FormatException(DayOfWeekRangeMessage);
                }
            }
        }
        catch (Exception)
        {
            CronThrow.FormatException("A numeric value between 1 and 5 must follow the '#' option");
        }

        var data = GetSet(type);
        data.Add(val);
    }

    private void HandleWOption(int val, int type, int i)
    {
        if (type != CronExpressionConstants.DayOfMonth)
        {
            CronThrow.FormatException($"'W' option is not valid here. (pos={i})");
        }

        if (val < 1)
        {
            CronThrow.FormatException("The 'W' option only makes sense with a day-of-month value of 1 or greater");
        }
        if (val > 31)
        {
            CronThrow.FormatException("The 'W' option does not make sense with values larger than 31 (max number of days in a month)");
        }

        // Track the specific 'nW' day rather than adding it to the numeric day
        // set, so its weekday shift is applied to this day alone.
        (nearestWeekdays ??= []).Add(val);
    }

    private void HandleLOption(int val, int type, int pos)
    {
        if (type == CronExpressionConstants.DayOfWeek)
        {
            if (val is < 1 or > 7)
            {
                CronThrow.FormatException(DayOfWeekRangeMessage);
            }

            lastDayOfWeek = true;
        }
        else
        {
            CronThrow.FormatException($"'L' option is not valid here. (pos={pos})");
        }

        var data = GetSet(type);
        data.Add(val);
    }

    /// <summary>
    /// Gets the cron expression string.
    /// </summary>
    /// <value>The cron expression string.</value>
    public string CronExpressionString { get; }

    private static int SkipWhiteSpace(int position, ReadOnlySpan<char> str)
    {
        for (; position < str.Length && char.IsWhiteSpace(str[position]); position++)
        {
        }

        return position;
    }

    private static int FindNextWhiteSpace(int position, ReadOnlySpan<char> str)
    {
        for (; position < str.Length && !char.IsWhiteSpace(str[position]); position++)
        {
        }

        return position;
    }

    private static (int min, int max, string errorMessage) GetValidationParameters(int type)
    {
        return type switch
        {
            CronExpressionConstants.Second or CronExpressionConstants.Minute
                => (0, 59, "Minute and Second values must be between 0 and 59"),
            CronExpressionConstants.Hour
                => (0, 23, "Hour values must be between 0 and 23"),
            CronExpressionConstants.DayOfMonth
                => (1, 31, "Day of month values must be between 1 and 31"),
            CronExpressionConstants.Month
                => (1, 12, "Month values must be between 1 and 12"),
            CronExpressionConstants.DayOfWeek
                => (1, 7, DayOfWeekRangeMessage),
            CronExpressionConstants.Year
                => (TriggerConstants.EarliestYear, TriggerConstants.YearToGiveUpSchedulingAt, $"Year values must be between {TriggerConstants.EarliestYear} and {TriggerConstants.YearToGiveUpSchedulingAt}"),
            _ => throw new ArgumentOutOfRangeException(nameof(type), "Invalid cron expression type")
        };
    }

    private static bool IsSpecialValue(int val, int type)
    {
        return val == CronExpressionConstants.AllSpec ||
               (type is CronExpressionConstants.DayOfMonth or CronExpressionConstants.DayOfWeek &&
                val == CronExpressionConstants.NoSpec);
    }

    private static void ValidateSetValues(int val, int end, int type)
    {
        var (min, max, errorMessage) = GetValidationParameters(type);

        if ((val < min || val > max || end > max) &&
            !IsSpecialValue(val, type))
        {
            CronThrow.FormatException(errorMessage);
        }
    }

    private static (int startAt, int stopAt) GetRangeForType(int type, int val, int end)
    {
        return type switch
        {
            CronExpressionConstants.Second or CronExpressionConstants.Minute => (GetStartAt(val, 0), GetStopAt(end, 59)),
            CronExpressionConstants.Hour => (GetStartAt(val, 0), GetStopAt(end, 23)),
            CronExpressionConstants.DayOfMonth => (GetStartAt(val, 1), GetStopAt(end, 31)),
            CronExpressionConstants.Month => (GetStartAt(val, 1), GetStopAt(end, 12)),
            CronExpressionConstants.DayOfWeek => (GetStartAt(val, 1), GetStopAt(end, 7)),
            CronExpressionConstants.Year => (GetStartAt(val, TriggerConstants.EarliestYear), GetStopAt(end, TriggerConstants.YearToGiveUpSchedulingAt)),
            _ => CronThrow.ArgumentException<(int, int)>("Unexpected type encountered")
        };
    }

    /// <summary>
    /// Gets the max value for the cron expression type.
    /// </summary>
    /// <param name="type"> The type of the cron expression</param>
    /// <param name="startAt"> The start value</param>
    /// <param name="stopAt"> The stop value</param>
    /// <returns>Returns -1 if stopAt is less than startAt otherwise returns the max value for the type</returns>
    private static int GetMaxValueForType(int type, int startAt, int stopAt)
    {
        if (stopAt >= startAt) return -1;

        return type switch
        {
            CronExpressionConstants.Second or CronExpressionConstants.Minute => 60,
            CronExpressionConstants.Hour => 24,
            CronExpressionConstants.Month => 12,
            CronExpressionConstants.DayOfWeek => 7,
            CronExpressionConstants.DayOfMonth => 31,
            CronExpressionConstants.Year => CronThrow.ArgumentException<int>("Start year must be less than stop year"),
            _ => CronThrow.ArgumentException<int>("Unexpected type encountered")
        };
    }

    private static int GetStartAt(int val, int defaultValue) =>
        val is -1 or CronExpressionConstants.AllSpec ? defaultValue : val;

    private static int GetStopAt(int end, int defaultValue) =>
        end == -1 ? defaultValue : end;

    private void AddToSet(int val, int end, int incr, int type)
    {
        ValidateSetValues(val, end, type);

        var data = GetSet(type);

        if (incr is 0 or -1 && val != CronExpressionConstants.AllSpec)
        {
            data.Add(val != -1 ? val : CronExpressionConstants.NoSpec);
            return;
        }

        if (val == CronExpressionConstants.AllSpec && incr <= 0)
        {
            data.Add(CronExpressionConstants.AllSpec);
            // skip adding other data, we check this wildcard in TryGetMinValueStartingFrom
            return;
        }

        var (startAt, stopAt) = GetRangeForType(type, val, end);

        // if the end of the range is before the start, then we need to overflow into
        // the next day, month etc. This is done by adding the maximum amount for that
        // type, and using modulus max to determine the value being added.
        var max = GetMaxValueForType(type, startAt, stopAt);
        if (max != -1)
            stopAt += max;

        for (var i = startAt; i <= stopAt; i += incr)
        {
            if (max == -1)
            {
                // ie: there's no max to overflow over
                data.Add(i);
            }
            else
            {
                // take the modulus to get the real value
                var i2 = i % max;

                // 1-indexed ranges should not include 0, and should include their max
                if (i2 == 0 && (type == CronExpressionConstants.Month
                                || type == CronExpressionConstants.DayOfWeek
                                || type == CronExpressionConstants.DayOfMonth))
                {
                    i2 = max;
                }

                data.Add(i2);
            }
        }
    }

    /// <summary>
    /// Gets the set of given type.
    /// </summary>
    internal CronField GetSet(int type)
    {
        var field = type switch
        {
            CronExpressionConstants.Second => seconds,
            CronExpressionConstants.Minute => minutes,
            CronExpressionConstants.Hour => hours,
            CronExpressionConstants.DayOfMonth => daysOfMonth,
            CronExpressionConstants.Month => months,
            CronExpressionConstants.DayOfWeek => daysOfWeek,
            CronExpressionConstants.Year => years,
            _ => default
        };

        if (field is null)
        {
            CronThrow.ArgumentOutOfRangeException(nameof(type));
        }

        return field;
    }

    private static ValueAndPosition GetValue(int v, ReadOnlySpan<char> s, int i)
    {
        var c = s[i];

        var builder = new StringBuilder(s.Length);
        builder.Append(v);

        while (char.IsDigit(c))
        {
            builder.Append(c);
            i++;
            if (i >= s.Length)
            {
                break;
            }

            c = s[i];
        }

        var value = Convert.ToInt32(builder.ToString(), CultureInfo.InvariantCulture);
        var pos = i < s.Length ? i : i + 1;
        return new ValueAndPosition(value, pos);
    }

    /// <summary>
    /// Gets the numeric value from string.
    /// </summary>
    private static int GetNumericValue(ReadOnlySpan<char> s, int i)
    {
        var endOfVal = CronExpression.FindNextWhiteSpace(i, s);
        return ToInt32(s.Slice(i, endOfVal - i));
    }

    /// <summary>
    /// Gets the month number.
    /// </summary>
    /// <param name="s">The string to map with.</param>
    private static int GetMonthNumber(ReadOnlySpan<char> s)
    {
        return s switch
        {
            "JAN" => 0,
            "FEB" => 1,
            "MAR" => 2,
            "APR" => 3,
            "MAY" => 4,
            "JUN" => 5,
            "JUL" => 6,
            "AUG" => 7,
            "SEP" => 8,
            "OCT" => 9,
            "NOV" => 10,
            "DEC" => 11,
            _ => -1
        };
    }

    private static int GetDayOfWeekNumber(ReadOnlySpan<char> s)
    {
        return s switch
        {
            "SUN" => 1,
            "MON" => 2,
            "TUE" => 3,
            "WED" => 4,
            "THU" => 5,
            "FRI" => 6,
            "SAT" => 7,
            _ => -1
        };
    }

    /// <summary>
    /// The advice half of the five-field error message: the seconds-first rewrite, and - when the
    /// day-of-week field is a bare number - the Quartz spelling of the day that number named in crontab.
    /// Prepending a seconds field keeps the digit, and the same digit is a different day in the two
    /// dialects, so advice that stopped at the rewrite moved the schedule by a day without saying so.
    /// It ends by naming <see cref="CronFormat.Unix" />, which does the whole rewrite for the caller.
    /// </summary>
    private static string FiveFieldAdvice(string expression)
    {
        string prepend = $"Prepend a seconds field: \"0 {expression}\". "
                         + "Note that Quartz numbers days of week 1-7 starting at Sunday where Unix cron uses 0-6, so ";

        // Rewriting by hand is one way out; the other is not to rewrite at all, because the five-field
        // form is a dialect Quartz reads and not only a mistake it rejects.
        const string orReadItAsUnix = " Or read it as written, renumbering and all, with CronExpression.Parse(expression, CronFormat.Unix).";

        string[] fields = expression.Split((char[]?) null, StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length == 5
            && int.TryParse(fields[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out int unixDayOfWeek)
            && unixDayOfWeek is >= 0 and <= 7)
        {
            int quartzDayOfWeek = unixDayOfWeek % 7 + 1;
            // day-of-month has to yield, or the two day fields would both name days
            string dayOfMonth = fields[2] is "*" or "?" ? "?" : fields[2];
            return prepend
                   + $"if '{fields[4]}' meant {(DayOfWeek) (quartzDayOfWeek - 1)} the Quartz spelling is "
                   + $"\"0 {fields[0]} {fields[1]} {dayOfMonth} {fields[3]} {DayOfWeekNames[quartzDayOfWeek]}\"."
                   + orReadItAsUnix;
        }

        return prepend + "respell numeric day-of-week values or use names (SUN, MON, ...)." + orReadItAsUnix;
    }

    /// <summary>
    /// Rejects a textual day-of-week step whose step is not a step: the number after the <c>/</c> has to
    /// be a whole number from 1 to 7, which is what the numeric spelling beside it takes. A step of 0 is
    /// left to <see cref="CheckIncrementRange" />, so that <c>MON/0</c> and <c>2/0</c> say the same thing.
    /// </summary>
    private static void CheckTextualDayOfWeekStep(ReadOnlySpan<char> dayName, int dayOfWeek, ReadOnlySpan<char> stepText)
    {
        if (!int.TryParse(stepText, NumberStyles.None, CultureInfo.InvariantCulture, out int step) || step > 7)
        {
            CronThrow.FormatException(TextualDayOfWeekStepMessage(dayName, dayOfWeek, stepText));
        }
    }

    /// <summary>
    /// Builds the rejection message for a textual day-of-week followed by something that is not a step,
    /// such as <c>MON/X</c> or <c>SUN/9</c>. The message says what the token would have meant had the
    /// step been one, and what Quartz.NET 3.x read it as instead — a caller who writes an out-of-range
    /// step here is usually reaching for that fortnight, which lives somewhere else now.
    /// </summary>
    /// <param name="dayName">the three-letter day name that was written, e.g. <c>MON</c></param>
    /// <param name="dayOfWeek">that day in Quartz's 1-7 numbering</param>
    /// <param name="stepText">everything after the <c>/</c>, which need not be a number</param>
    private static string TextualDayOfWeekStepMessage(ReadOnlySpan<char> dayName, int dayOfWeek, ReadOnlySpan<char> stepText)
    {
        int step = int.TryParse(stepText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) && parsed is >= 1 and <= 7
            ? parsed
            : 2;

        return $"'{dayName.ToString()}/{stepText.ToString()}' is not a step: the value after '/' has to be a whole number from 1 to 7, "
               + $"the same one '{dayOfWeek}/{stepText.ToString()}' would take. A textual day-of-week followed by a step means what its "
               + $"numeric twin means, so '{dayName.ToString()}/{step}' is '{StepThroughWeek(dayOfWeek, step)}' - a step through the week. "
               + "Quartz.NET 3.x read it as \"every N weeks\" instead, and that reading is gone because its fortnight had no stable phase - "
               + "a misfire, a restart or a failover recomputed it from a different day and moved it. "
               + $"RecurrenceScheduleBuilder.Create(\"FREQ=WEEKLY;INTERVAL={step};BYDAY={RecurrenceDayCodes[dayOfWeek]}\") is one "
               + $"{DayOfWeekNames[dayOfWeek]} every {step} weeks, and keeps its phase.";
    }

    /// <summary>
    /// Renders the day names a step through the week produces, e.g. Monday by 2 is <c>MON,WED,FRI</c>.
    /// The list stops at Saturday and does not wrap, which is what <c>MON/2</c> and <c>2/2</c> mean.
    /// </summary>
    private static string StepThroughWeek(int dayOfWeek, int step)
    {
        StringBuilder builder = new StringBuilder();
        for (int day = dayOfWeek; day <= 7; day += step)
        {
            if (builder.Length > 0)
            {
                builder.Append(',');
            }

            builder.Append(DayOfWeekNames[day]);
        }

        return builder.ToString();
    }

    /// <summary>
    /// Progress next fire time seconds
    /// </summary>
    private NextFireTimeCursor ProgressNextFireTimeSecond(DateTimeOffset d)
    {
        var sec = d.Second;
        if (seconds.TryGetMinValueStartingFrom(sec, out var min))
        {
            // already a valid second - nothing to change, avoid rebuilding the date
            if (min == sec)
            {
                return new NextFireTimeCursor(false, d);
            }

            sec = min;
        }
        else
        {
            sec = seconds.Min;
            d = d.AddMinutes(1);
        }

        return new NextFireTimeCursor(false, new DateTimeOffset(d.Year, d.Month, d.Day, d.Hour, d.Minute, sec, d.Millisecond, d.Offset));
    }

    /// <summary>
    /// Progress next Fire time Minutes
    /// </summary>
    /// <param name="d">NextFireTimeCheck</param>
    private NextFireTimeCursor ProgressNextFireTimeMinute(DateTimeOffset d)
    {
        var minute = d.Minute;
        var hr = d.Hour;
        var t = -1;

        if (minutes.TryGetMinValueStartingFrom(minute, out var min))
        {
            t = minute;
            minute = min;
        }
        else
        {
            minute = minutes.Min;
            hr++;
        }

        if (minute != t)
        {
            d = new DateTimeOffset(d.Year, d.Month, d.Day, d.Hour, minute, 0, d.Millisecond, d.Offset);
            d = SetCalendarHour(d, hr);
            return new NextFireTimeCursor(true, d);
        }

        // minute unchanged - the rebuilt date would equal d, so return it as-is
        return new NextFireTimeCursor(false, d);
    }

    /// <summary>
    /// Progress next fire time Hour
    /// </summary>
    /// <param name="d">NextFireTimeCheck</param>
    private NextFireTimeCursor ProgressNextFireTimeHour(DateTimeOffset d)
    {
        int hour;
        var day = d.Day;
        var t = -1;

        if (hours.TryGetMinValueStartingFrom(d.Hour, out var min))
        {
            t = d.Hour;
            hour = min;
        }
        else
        {
            hour = hours.Min;
            day++;
        }

        if (hour != t)
        {
            var daysInMonth = DateTime.DaysInMonth(d.Year, d.Month);
            if (day > daysInMonth)
            {
                d = new DateTimeOffset(d.Year, d.Month, daysInMonth, d.Hour, 0, 0, d.Millisecond, d.Offset).AddDays(day - daysInMonth);
            }
            else
            {
                d = new DateTimeOffset(d.Year, d.Month, day, d.Hour, 0, 0, d.Millisecond, d.Offset);
            }

            d = SetCalendarHour(d, hour);
            return new NextFireTimeCursor(true, d);
        }

        // hour unchanged - the rebuilt date would equal d, so return it as-is
        return new NextFireTimeCursor(false, d);
    }

    /// <summary>
    /// The days of one month this expression's day-of-month field names, as a bitmask where bit
    /// <c>n</c> is day <c>n</c>, with the 'L' and 'W' modifiers resolved for that month.
    /// </summary>
    /// <remarks>
    /// Takes a year and a month rather than a date because a month is all it reads, and because the
    /// next-fire-time fast path has no date to hand it - only two integers it is walking.
    /// </remarks>
    private uint CalculateDaysOfMonth(int year, int month)
    {
        // Build the candidate days as a bitmask (days 1-31) instead of allocating
        // a SortedSet per call. 'L'/'LW'/'L-n'/'nW' add no concrete days to the
        // field, so the field bits start empty for those.
        var dayMask = daysOfMonth.GetDayBits();

        int endDayOfMonth = GetLastDayOfMonth(month, year);

        // Resolve each 'nW' to the weekday nearest its own day (not the smallest
        // day in the field).
        if (nearestWeekdays is not null)
        {
            foreach (var day in nearestWeekdays)
            {
                dayMask = SetDayBit(dayMask, ResolveNearestWeekday(year, month, day, endDayOfMonth));
            }
        }

        if (lastDaySpecs is not null)
        {
            foreach (var spec in lastDaySpecs)
            {
                int lastDayWithOffset = endDayOfMonth - spec.Offset;
                int candidate = spec.NearestWeekday
                    ? CalculateNearestWeekdayForLastDay(year, month, lastDayWithOffset, spec.WeekdayOffset, endDayOfMonth)
                    : lastDayWithOffset;
                dayMask = SetDayBit(dayMask, candidate);
            }
        }

        return dayMask;
    }

    // Sets the bit for a day, dropping days outside 1-31 (e.g. a large negative
    // L-offset in a short month). Such a "day" never matched under the previous
    // SortedSet implementation either, so behavior is preserved.
    private static uint SetDayBit(uint dayMask, int day)
    {
        return day is >= 1 and <= 31 ? dayMask | (1u << day) : dayMask;
    }

    // Bitmask equivalent of the day-of-month SortedSet lookup: the smallest
    // candidate day >= startDay. A day already passed (e.g. a 'W' that shifted to
    // an earlier weekday) is simply not >= startDay, so the caller wraps to the
    // next month, exactly like the numeric path.
    private static bool TryGetNextDay(uint dayMask, int startDay, out int minimumDay)
    {
        uint atOrAbove = dayMask & (~0u << startDay);
        if (atOrAbove != 0)
        {
            minimumDay = BitUtil.TrailingZeroCount(atOrAbove);
            return true;
        }

        minimumDay = 0;
        return false;
    }

    /// <summary>
    /// Calculates the nearest weekday for the last day of the month. Applies the
    /// standard bidirectional nearest-weekday shift, then subtracts the optional
    /// trailing weekday offset ('LW-n'), falling back to the 1st when it underflows
    /// the month.
    /// </summary>
    /// <param name="year">The year of the month being resolved.</param>
    /// <param name="month">The month being resolved.</param>
    /// <param name="lastDayOfMonthWithOffset">The last day of the month with the offset applied.</param>
    /// <param name="weekdayOffset">Optional trailing offset applied after the weekday shift ('LW-n').</param>
    /// <param name="endDayOfMonth">The last day of the current month.</param>
    /// <returns>The calculated last day of the month, adjusted to the nearest weekday.</returns>
    private static int CalculateNearestWeekdayForLastDay(int year, int month, int lastDayOfMonthWithOffset, int weekdayOffset, int endDayOfMonth)
    {
        // A non-positive base day (e.g. 'L-30W' in a short month) never matches;
        // return it unchanged so SetDayBit drops it.
        if (lastDayOfMonthWithOffset < 1)
        {
            return lastDayOfMonthWithOffset;
        }

        // Day-of-week doesn't depend on time or offset, so a plain DateTime suffices.
        var dayOfWeek = new DateTime(year, month, lastDayOfMonthWithOffset).DayOfWeek;
        var calculatedDay = AdjustDayToNearestWeekday(lastDayOfMonthWithOffset, dayOfWeek, endDayOfMonth) - weekdayOffset;

        // If the trailing offset crossed to the prior month, fall back to the 1st.
        if (calculatedDay < 1)
        {
            calculatedDay = 1;
        }

        return calculatedDay;
    }

    /// <summary>
    /// Resolves a single 'nW' day to the weekday nearest it, clamping a day past
    /// the end of the month to the last day first.
    /// </summary>
    /// <param name="year">The year of the month being resolved.</param>
    /// <param name="month">The month being resolved.</param>
    /// <param name="day">The day the 'W' was attached to.</param>
    /// <param name="endDayOfMonth">The last day of the current month.</param>
    /// <returns>The weekday nearest <paramref name="day" />, clamped into the month.</returns>
    private static int ResolveNearestWeekday(int year, int month, int day, int endDayOfMonth)
    {
        int baseDay = day > endDayOfMonth ? endDayOfMonth : day;

        // Day-of-week doesn't depend on time or offset, so a plain DateTime suffices.
        DayOfWeek dayOfWeek = new DateTime(year, month, baseDay).DayOfWeek;

        return AdjustDayToNearestWeekday(baseDay, dayOfWeek, endDayOfMonth);
    }

    /// <summary>
    /// Adjusts the day to the nearest weekday based on the specified day of the week and the last day of the month.
    /// </summary>
    /// <param name="day">The day to adjust.</param>
    /// <param name="dayOfWeek">The day of the week.</param>
    /// <param name="endDayOfMonth">The end day of the month.</param>
    /// <returns>The adjusted day, staying within the current month.</returns>
    private static int AdjustDayToNearestWeekday(int day, DayOfWeek dayOfWeek, int endDayOfMonth)
    {
        return dayOfWeek switch
        {
            DayOfWeek.Saturday when day == 1 => day + 2,
            DayOfWeek.Saturday => day - 1,
            DayOfWeek.Sunday when day == endDayOfMonth => day - 2,
            DayOfWeek.Sunday => day + 1,
            _ => day
        };
    }

    /// <summary>
    /// A single 'L'-family day-of-month modifier: an offset from the last day of
    /// the month, whether to shift to the nearest weekday, and an optional
    /// post-shift weekday offset ('LW-n').
    /// </summary>
    private readonly struct LastDaySpec(int offset, bool nearestWeekday, int weekdayOffset)
    {
        public readonly int Offset = offset;
        public readonly bool NearestWeekday = nearestWeekday;
        public readonly int WeekdayOffset = weekdayOffset;
    }

    private NextFireTimeCursor ProgressNextFireTimeDayOfMonth(DateTimeOffset d)
    {
        var day = d.Day;
        var month = d.Month;
        var t = -1;
        var tmon = month;

        // get day by day of month rule
        if (lastDaySpecs is null && nearestWeekdays is null)
        {
            // Common case: no 'L'/'W' modifier. Query the bitmask field directly,
            // which avoids the per-call work in CalculateDaysOfMonth.
            if (daysOfMonth.TryGetMinValueStartingFrom(day, out var min))
            {
                t = day;
                day = min;

                // make sure we don't over-run a short month, such as february
                var lastDay = GetLastDayOfMonth(month, d.Year);
                if (day > lastDay)
                {
                    day = daysOfMonth.Min;
                    month++;
                }
            }
            else
            {
                day = daysOfMonth.Min;
                month++;
            }
        }
        else
        {
            // 'L' / 'W' modifiers: build the per-month candidate day bitmask and
            // pick the smallest match >= the current day that fits the month.
            var dayMask = CalculateDaysOfMonth(d.Year, d.Month);
            if (TryGetNextDay(dayMask, day, out var min) && min <= GetLastDayOfMonth(month, d.Year))
            {
                t = day;
                day = min;
            }
            else
            {
                // No usable candidate at/after the current day this month — advance
                // and re-evaluate from the first day of the next month. A 'W' can
                // shift a candidate to an earlier day than the current one, so the
                // day must not be carried forward.
                day = 1;
                month++;
            }
        }

        if (day != t || month != tmon)
        {
            if (month > 12)
            {
                d = new DateTimeOffset(d.Year, 12, day, 0, 0, 0, d.Offset).AddMonths(month - 12);
            }
            else
            {
                // This is to avoid a bug when moving from a month
                // with 30 or 31 days to a month with less. Causes an invalid datetime to be instantiated.
                // ex. 0 29 0 30 1 ? 2009 with the clock set to 1/30/2009
                var daysInMonth = DateTime.DaysInMonth(d.Year, month);
                if (day <= daysInMonth)
                {
                    d = new DateTimeOffset(d.Year, month, day, 0, 0, 0, d.Offset);
                }
                else
                {
                    d = new DateTimeOffset(d.Year, month, daysInMonth, 0, 0, 0, d.Offset).AddDays(day - daysInMonth);
                }
            }

            return new NextFireTimeCursor(true, d);
        }

        return new NextFireTimeCursor(false, d);
    }

    private NextFireTimeCursor ProgressNextFireTimeDayOfWeek(DateTimeOffset d)
    {
        var day = d.Day;
        var mon = d.Month;

        // get day by day of week rule
        if (lastDayOfWeek)
        {
            // are we looking for the last XXX day of
            // the month?
            var dow = daysOfWeek.Min; // desired
            // d-o-w
            var cDow = (int) d.DayOfWeek + 1; // current d-o-w
            var daysToAdd = 0;
            if (cDow < dow)
            {
                daysToAdd = dow - cDow;
            }

            if (cDow > dow)
            {
                daysToAdd = dow + (7 - cDow);
            }

            var lDay = GetLastDayOfMonth(mon, d.Year);

            if (day + daysToAdd > lDay)
            {
                // did we already miss the
                // last one?
                if (mon == 12)
                {
                    //will we pass the end of the year?
                    d = new DateTimeOffset(d.Year, mon - 11, 1, 0, 0, 0, d.Offset).AddYears(1);
                }
                else
                {
                    d = new DateTimeOffset(d.Year, mon + 1, 1, 0, 0, 0, d.Offset);
                }

                // we are promoting the month
                return new NextFireTimeCursor(true, d);
            }

            // find date of last occurrence of this day in this month...
            while (day + daysToAdd + 7 <= lDay)
            {
                daysToAdd += 7;
            }

            day += daysToAdd;

            if (daysToAdd > 0)
            {
                // we are not promoting the month
                return new NextFireTimeCursor(true, new DateTimeOffset(d.Year, mon, day, 0, 0, 0, d.Offset));
            }
        }
        else if (nthdayOfWeek != 0)
        {
            // are we looking for the Nth XXX day in the month?
            var dow = daysOfWeek.Min; // desired
            // d-o-w
            var cDow = (int) d.DayOfWeek + 1; // current d-o-w
            var daysToAdd = 0;
            if (cDow < dow)
            {
                daysToAdd = dow - cDow;
            }
            else if (cDow > dow)
            {
                daysToAdd = dow + (7 - cDow);
            }

            var dayShifted = daysToAdd > 0;

            day += daysToAdd;
            var weekOfMonth = day / 7;
            if (day % 7 > 0)
            {
                weekOfMonth++;
            }

            daysToAdd = (nthdayOfWeek - weekOfMonth) * 7;
            day += daysToAdd;
            if (daysToAdd < 0 || day > GetLastDayOfMonth(mon, d.Year))
            {
                if (mon == 12)
                {
                    d = new DateTimeOffset(d.Year, mon - 11, 1, 0, 0, 0, d.Offset).AddYears(1);
                }
                else
                {
                    d = new DateTimeOffset(d.Year, mon + 1, 1, 0, 0, 0, d.Offset);
                }

                // we are promoting the month
                return new NextFireTimeCursor(true, d);
            }

            if (daysToAdd > 0 || dayShifted)
            {
                // we are NOT promoting the month
                return new NextFireTimeCursor(true, new DateTimeOffset(d.Year, mon, day, 0, 0, 0, d.Offset));
            }
        }
        else
        {
            var cDow = (int) d.DayOfWeek + 1; // current d-o-w
            // desired d-o-w: next allowed at or after the current one, else the field minimum
            if (!daysOfWeek.TryGetMinValueStartingFrom(cDow, out var dow))
            {
                dow = daysOfWeek.Min;
            }

            var daysToAdd = 0;
            if (cDow < dow)
            {
                daysToAdd = dow - cDow;
            }

            if (cDow > dow)
            {
                daysToAdd = dow + (7 - cDow);
            }

            var lDay = GetLastDayOfMonth(mon, d.Year);

            if (day + daysToAdd > lDay)
            {
                // will we pass the end of the month?

                if (mon == 12)
                {
                    //will we pass the end of the year?
                    d = new DateTimeOffset(d.Year, mon - 11, 1, 0, 0, 0, d.Offset).AddYears(1);
                }
                else
                {
                    d = new DateTimeOffset(d.Year, mon + 1, 1, 0, 0, 0, d.Offset);
                }

                // we are promoting the month
                return new NextFireTimeCursor(true, d);
            }

            if (daysToAdd > 0)
            {
                // are we switching days?
                return new NextFireTimeCursor(true, new DateTimeOffset(d.Year, mon, day + daysToAdd, 0, 0, 0, d.Offset));
            }
        }

        // day unchanged - the rebuilt date would equal d, so return it as-is
        return new NextFireTimeCursor(false, day == d.Day
            ? d
            : new DateTimeOffset(d.Year, d.Month, day, d.Hour, d.Minute, d.Second, d.Offset));
    }

    /// <summary>
    /// A day field written exactly '*' or '?' names no days, so it restricts nothing. Anything else -
    /// a list, a range, a step, 'L', 'W', '#', 'nL' - names days, and restricts.
    /// </summary>
    /// <remarks>
    /// 'L', 'W' and the 'L-n' family add no values to the field; they are held in
    /// <c>lastDaySpecs</c>/<c>nearestWeekdays</c> and resolved per month. The field is therefore empty of
    /// both bits and markers for them, which reads as restricted - correct, and it needs no special case.
    /// </remarks>
    private static bool IsRestrictedDayField(CronField field)
    {
        return !field.Contains(CronExpressionConstants.AllSpec) && !field.Contains(CronExpressionConstants.NoSpec);
    }

    /// <summary>
    /// Progress next fire time day
    /// </summary>
    /// <remarks>
    /// A field that restricts nothing defers to the other one, and only two fields that both name days
    /// are unioned. This is the Unix <c>crontab(5)</c> rule: <c>0 15 10 1 * *</c> is the 1st of the
    /// month, <c>0 15 10 * * MON</c> is every Monday, and <c>0 15 10 1 * MON</c> is both. When neither
    /// field restricts, every day matches, and walking the unrestricted day-of-month field leaves the
    /// cursor exactly where it is - which is what "every day" means to the caller.
    /// </remarks>
    /// <param name="d">NextFireTimeCheck</param>
    private NextFireTimeCursor ProgressNextFireTimeDay(DateTimeOffset d)
    {
        bool dayOfMonthRestricted = IsRestrictedDayField(daysOfMonth);
        bool dayOfWeekRestricted = IsRestrictedDayField(daysOfWeek);
        if (!dayOfWeekRestricted)
        {
            return ProgressNextFireTimeDayOfMonth(d);
        }

        if (!dayOfMonthRestricted)
        {
            return ProgressNextFireTimeDayOfWeek(d);
        }

        var dayOfMonthProgressResult = ProgressNextFireTimeDayOfMonth(d);
        var dayOfWeekProgressResult = ProgressNextFireTimeDayOfWeek(d);
        if (dayOfMonthProgressResult.RestartLoop && dayOfWeekProgressResult.RestartLoop)
        {
            return dayOfWeekProgressResult.Date < dayOfMonthProgressResult.Date
                ? dayOfWeekProgressResult
                : dayOfMonthProgressResult;
        }

        // only 1 result has value then return it
        if (dayOfWeekProgressResult is { Date: { }, RestartLoop: false })
            return dayOfWeekProgressResult;
        if (dayOfMonthProgressResult is { Date: { }, RestartLoop: false })
            return dayOfMonthProgressResult;

        // both results have value, return earliest
        return dayOfWeekProgressResult.Date!.Value < dayOfMonthProgressResult.Date!.Value
            ? dayOfWeekProgressResult
            : dayOfMonthProgressResult;
    }

    /// <summary>
    /// Progress next fire time Month
    /// </summary>
    /// <param name="d">NextFireTimeCheck</param>
    private NextFireTimeCursor ProgressNextFireTimeMonth(DateTimeOffset d)
    {
        var mon = d.Month;
        var year = d.Year;
        var t = -1;

        if (months.TryGetMinValueStartingFrom(mon, out var min))
        {
            t = mon;
            mon = min;
        }
        else
        {
            mon = months.Min;
            year++;
        }

        // month unchanged - the rebuilt date would equal d, so return it as-is
        return mon != t
            ? new NextFireTimeCursor(true, new DateTimeOffset(year, mon, 1, 0, 0, 0, d.Offset))
            : new NextFireTimeCursor(false, d);
    }

    private NextFireTimeCursor ProgressNextFireTimeYear(DateTimeOffset d)
    {
        var year = d.Year;
        int t;
        if (years.TryGetMinValueStartingFrom(d.Year, out var min))
        {
            t = year;
            year = min;
        }
        else
        {
            // ran out of years...
            return new NextFireTimeCursor(false, null);
        }

        if (year != t)
        {
            return new NextFireTimeCursor(true, new DateTimeOffset(year, 1, 1, 0, 0, 0, d.Offset));
        }

        // year unchanged - the rebuilt date would equal d, so return it as-is
        return new NextFireTimeCursor(false, d);
    }

    /// <summary>
    /// Runs the per-field progressors (second, minute, hour, day, month, year)
    /// in order, stopping early when one signals a restart or runs out of dates.
    /// Replaces a delegate-array iteration so the next-fire-time loop allocates
    /// nothing per call.
    /// </summary>
    private NextFireTimeCursor ProgressNextFireTime(DateTimeOffset d)
    {
        var cursor = ProgressNextFireTimeSecond(d);
        if (cursor.RestartLoop || cursor.Date is null)
        {
            return cursor;
        }

        cursor = ProgressNextFireTimeMinute(cursor.Date.Value);
        if (cursor.RestartLoop || cursor.Date is null)
        {
            return cursor;
        }

        cursor = ProgressNextFireTimeHour(cursor.Date.Value);
        if (cursor.RestartLoop || cursor.Date is null)
        {
            return cursor;
        }

        cursor = ProgressNextFireTimeDay(cursor.Date.Value);
        if (cursor.RestartLoop || cursor.Date is null)
        {
            return cursor;
        }

        cursor = ProgressNextFireTimeMonth(cursor.Date.Value);
        if (cursor.RestartLoop || cursor.Date is null)
        {
            return cursor;
        }

        return ProgressNextFireTimeYear(cursor.Date.Value);
    }

    /// <summary>
    /// Gets the next fire time after the given time.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Daylight saving time transitions in the configured <see cref="TimeZone"/> are handled as
    /// follows: a scheduled wall-clock time that does not exist (spring-forward gap) fires at the
    /// end of the gap — the instant the clocks moved, which is the first instant the zone's clock
    /// reads at or past the scheduled time. A daily 02:30 schedule over a 02:00-03:00 gap fires at
    /// 03:00. A wall-clock time that occurs twice (fall-back overlap) fires at its first occurrence.
    /// </para>
    /// <para>
    /// The gap's end is also the only in-gap answer <see cref="IsSatisfiedBy" /> can reproduce,
    /// because a spring-forward gap takes no real time: its start and its end are the same instant,
    /// so a search that begins one second earlier rewinds into the gap and arrives back at it. Every
    /// wall clock the gap swallowed therefore names that one instant, and an expression matching
    /// several of them fires once rather than once per match.
    /// </para>
    /// </remarks>
    /// <param name="afterTimeUtc">The UTC time to start searching from.</param>
    internal DateTimeOffset? GetTimeAfter(DateTimeOffset afterTimeUtc)
    {
        // The steady-state path is an integer walk over the field bitmasks at an offset read from a
        // table, so it asks the time zone nothing. It answers only where it can prove the answer is
        // the one below - inside a stretch of time the zone's offset is constant over and no
        // transition comes within two days of - and leaves the result null everywhere else, so the
        // body below is what every daylight-saving edge still runs. CronExpression.FastPath.cs
        // carries that argument in full.
        //
        // The hook is an old-style partial method, whose call compiles away where no part implements
        // it: Quartz.Analyzers links this file into a netstandard2.0 assembly so that a cron literal
        // is read at build time by this parser rather than a second one, and links no fast path,
        // because an analyzer computes no fire times.
        DateTimeOffset? fast = null;
        TryTimeAfterFast(afterTimeUtc, ref fast);
        if (fast is not null)
        {
            return fast;
        }

        return GetTimeAfterSlow(afterTimeUtc);
    }

    /// <summary>
    /// Answers <see cref="GetTimeAfter" /> without consulting the time zone, or leaves
    /// <paramref name="result" /> null for the search to run <see cref="GetTimeAfterSlow" />.
    /// Implemented in <c>CronExpression.FastPath.cs</c>, which is not part of every assembly this
    /// file is compiled into.
    /// </summary>
    /// <param name="afterTimeUtc">The UTC time to start searching from.</param>
    /// <param name="result">The next fire time, when the fast path could compute it.</param>
    partial void TryTimeAfterFast(DateTimeOffset afterTimeUtc, ref DateTimeOffset? result);

    /// <summary>
    /// The zone-resolving next-fire-time search: a walk in wall clock, then a resolution of the wall
    /// clock it lands on against the configured <see cref="TimeZone" />. Every daylight-saving rule
    /// <see cref="GetTimeAfter" /> documents lives here, and the fast path in front of it answers
    /// only where this would answer the same.
    /// </summary>
    /// <param name="afterTimeUtc">The UTC time to start searching from.</param>
    internal DateTimeOffset? GetTimeAfterSlow(DateTimeOffset afterTimeUtc)
    {
        // move ahead one second, since we're computing the time *after* the
        // given time
        afterTimeUtc = afterTimeUtc.AddSeconds(1);

        // CronTrigger does not deal with milliseconds
        var d = CreateDateTimeWithoutMilliseconds(afterTimeUtc);

        // the whole-second floor the search starts from; sub-second ticks on afterTimeUtc must not
        // influence the fall-back demotion below or the result stops being monotonic in the input
        var afterTimeUtcFloor = d;

        // change to specified time zone
        d = TimeZones.ConvertTime(d, TimeZone);

        // The walk runs in wall clock, so it has to start at the earliest wall clock the search has
        // not already examined. Converting the instant gives that wall clock everywhere except at
        // the end of a spring-forward gap, where it is the first reading AFTER the wall clocks the
        // gap swallowed - and those have not been examined, because the instant one second earlier
        // is still before the gap. Rewinding into the gap is what makes GetTimeAfter(t - 1s) == t
        // hold for a fire the gap produced, and so what makes IsSatisfiedBy agree with it. The guard
        // is false at every fall-back transition, so the ambiguous-time rules below are untouched by
        // construction rather than by argument, and a zone that never moves its clocks pays one bool
        // read. The tick test keeps a caller asking from DateTimeOffset.MinValue - which a zone west
        // of UTC clamps to - from underflowing.
        if (TimeZone.SupportsDaylightSavingTime
            && d.Ticks >= TimeSpan.TicksPerSecond
            && TimeZone.IsInvalidTime(d.DateTime.AddSeconds(-1)))
        {
            d = new DateTimeOffset(TimeZones.WalkToGapStart(d.DateTime, TimeZone), d.Offset);
        }

        var nextFireTimeCursor = new NextFireTimeCursor(false, d);
        var foundNextFireTime = false;

        // loop until we've computed the next time, or we've past the endTime
        while (!foundNextFireTime)
        {
            // Run the field progressors in order. Calling them directly (rather
            // than iterating a delegate array) keeps this hot path allocation-free.
            nextFireTimeCursor = ProgressNextFireTime(nextFireTimeCursor.Date!.Value);

            // test for expressions that never generate a valid fire date,
            if (nextFireTimeCursor.Date is null || nextFireTimeCursor.Date.Value.Year > TriggerConstants.YearToGiveUpSchedulingAt)
            {
                return null; // ran out of years
            }

            if (nextFireTimeCursor.RestartLoop)
            {
                continue;
            }

            // apply the proper offset for this date. A wall clock that exists resolves exactly as
            // ResolveLocal would; one the spring-forward gap swallowed is answered with the instant
            // the clocks moved, which is the first instant the zone's clock reads at or past it.
            var localDateTime = nextFireTimeCursor.Date.Value.DateTime;
            d = TimeZones.FirstInstantAtOrAfterLocal(localDateTime, TimeZone);
            foundNextFireTime = true;

            // During DST fall-back transitions an ambiguous local time resolves to its first
            // occurrence. When the search started inside the repeated interval, that occurrence
            // can precede the search floor, which would make the trigger fire endlessly. In that
            // case use the other occurrence of the same wall-clock time: the earlier occurrence
            // always carries the greater offset, so the later one is Min() of the two ambiguous
            // offsets, whatever the size or sign of the zone's daylight delta. Compare against
            // the whole-second floor the search actually started from - comparing against a
            // sub-second afterTimeUtc would demote a valid fire, making the result non-monotonic
            // in the input and breaking GetPreviousValidTimeBefore's binary search.
            if (d.ToUniversalTime() < afterTimeUtcFloor && TimeZone.IsAmbiguousTime(localDateTime))
            {
                TimeSpan laterOccurrenceOffset = TimeZone.GetAmbiguousTimeOffsets(localDateTime).Min();
                d = new DateTimeOffset(localDateTime, laterOccurrenceOffset);
            }
        }

        if (hasIntervalSemantics && TimeZone.SupportsDaylightSavingTime)
        {
            d = ApplySecondAmbiguousPassIfNeeded(d, afterTimeUtcFloor);
        }

        return d.ToUniversalTime();
    }

    /// <summary>
    /// Makes interval expressions fire through both occurrences of the repeated fall-back window.
    /// </summary>
    /// <remarks>
    /// The wall-clock walk in <see cref="GetTimeAfter"/> steps straight from the last wall-clock
    /// minute of the ambiguous window to the first one after it, so when the search starts inside
    /// the window's first (daylight) pass the entire second (standard) pass would be skipped - an
    /// "every minute" schedule would silently not fire for a whole hour of real time. When that
    /// happens, this re-runs the search from the transition instant: inside that call the
    /// fall-back demotion resolves the found wall-clock time to its second occurrence, and the
    /// recursion terminates because the restarted search no longer begins in the daylight pass.
    /// Fixed-time expressions keep the fire-once-at-first-occurrence rule.
    /// </remarks>
    private DateTimeOffset ApplySecondAmbiguousPassIfNeeded(DateTimeOffset candidate, DateTimeOffset afterTimeUtcFloor)
    {
        var afterLocal = TimeZones.ConvertTime(afterTimeUtcFloor, TimeZone);
        DateTime afterWallClock = afterLocal.DateTime;

        if (!TimeZone.IsAmbiguousTime(afterWallClock))
        {
            return candidate;
        }

        TimeSpan[] offsets = TimeZone.GetAmbiguousTimeOffsets(afterWallClock);
        TimeSpan daylightOffset = offsets.Max();
        if (afterLocal.Offset != daylightOffset)
        {
            // already inside the second (standard) pass; the demotion in GetTimeAfter walks it
            return candidate;
        }

        if (!TimeZones.TryGetAmbiguousWindow(afterWallClock, TimeZone, out DateTime windowStart, out _))
        {
            return candidate;
        }

        var secondPassStart = new DateTimeOffset(windowStart, offsets.Min());
        if (candidate.ToUniversalTime() < secondPassStart.ToUniversalTime())
        {
            // the next fire is still inside the first pass; nothing was skipped yet
            return candidate;
        }

        DateTimeOffset? secondPassFire = GetTimeAfter(secondPassStart.AddSeconds(-1));
        if (secondPassFire is not null && secondPassFire.Value < candidate.ToUniversalTime())
        {
            return secondPassFire.Value;
        }

        return candidate;
    }

    /// <summary>
    /// Creates the date time without milliseconds.
    /// </summary>
    /// <param name="time">The time.</param>
    private static DateTimeOffset CreateDateTimeWithoutMilliseconds(DateTimeOffset time)
    {
        return new DateTimeOffset(time.Year, time.Month, time.Day, time.Hour, time.Minute, time.Second, time.Offset);
    }

    /// <summary>
    /// Advance the calendar to the particular hour paying particular attention
    /// to daylight saving problems.
    /// </summary>
    /// <param name="date">The date.</param>
    /// <param name="hour">The hour.</param>
    private static DateTimeOffset SetCalendarHour(DateTimeOffset date, int hour)
    {
        // Java version of Quartz uses lenient calendar
        // so hour 24 creates day increment and zeroes hour
        var hourToSet = hour;
        if (hourToSet == 24)
        {
            hourToSet = 0;
        }

        var d = new DateTimeOffset(date.Year, date.Month, date.Day, hourToSet, date.Minute, date.Second, date.Millisecond, date.Offset);
        if (hour == 24)
        {
            // increment day
            d = d.AddDays(1);
        }

        return d;
    }

    /// <summary>
    /// Returns the latest time before <paramref name="endTime" /> that this expression fires at,
    /// the mirror of <see cref="GetNextValidTimeAfter" />.
    /// </summary>
    /// <param name="endTime">The instant to search back from; the result is strictly before it.</param>
    /// <returns>The preceding fire time, or <see langword="null" /> when the expression has none.</returns>
    public DateTimeOffset? GetPreviousValidTimeBefore(DateTimeOffset endTime)
    {
        long end = endTime.Ticks;
        // Start at year 2 so that DateTimeOffset constructions inside GetTimeAfter —
        // which combine year/month/day with a timezone offset of up to +14 hours —
        // cannot produce a UTC instant below year 1.
        long min = new DateTimeOffset(2, 1, 1, 0, 0, 0, TimeSpan.Zero).Ticks;
        long max = end;

        if (end <= min)
        {
            return null;
        }

        DateTimeOffset date = new DateTimeOffset(min, TimeSpan.Zero);
        DateTimeOffset? after = GetTimeAfter(date);
        if (after == null || after.Value.Ticks >= end)
        {
            return null;
        }

        // Inverse binary search for tighter lower bound
        long interval = TimeSpan.FromHours(1).Ticks;
        while (interval < max - min)
        {
            date = new DateTimeOffset(max - interval, TimeSpan.Zero);
            after = GetTimeAfter(date);
            if (after != null && after.Value.Ticks < max)
            {
                min = date.Ticks;
                break;
            }

            interval *= 2;
        }

        // Binary search to find the previous match time
        var secondTicks = TimeSpan.FromSeconds(1).Ticks;
        while (max - min > secondTicks)
        {
            long mid = (min + max) >> 1;
            date = new DateTimeOffset(mid, TimeSpan.Zero);
            after = GetTimeAfter(date);

            if (after != null && after.Value.Ticks < end)
            {
                min = mid;
            }
            else
            {
                max = mid;
            }
        }

        long roundedTicks = max - (max % secondTicks);
        return new DateTimeOffset(roundedTicks, TimeSpan.Zero);
    }

    /// <summary>
    /// Gets the last day of month.
    /// </summary>
    private static int GetLastDayOfMonth(int monthNum, int year)
    {
        return DateTime.DaysInMonth(year, monthNum);
    }

    private static int ToInt32(char c) => c - '0';

    private static int ToInt32(ReadOnlySpan<char> span)
    {
        return int.Parse(span);
    }

    /// <summary>
    /// Determines whether the specified <see cref="CronExpression"/> is equal to the current <see cref="CronExpression"/>.
    /// </summary>
    /// <returns>
    /// true if the specified <see cref="CronExpression"/> is equal to the current <see cref="CronExpression"/>; otherwise, false.
    /// </returns>
    /// <param name="other">The <see cref="CronExpression"/> to compare with the current <see cref="CronExpression"/>. </param>
    public bool Equals(CronExpression? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;
        return string.Equals(other.CronExpressionString, CronExpressionString, StringComparison.Ordinal) && Equals(other.TimeZone, TimeZone);
    }

    /// <summary>
    /// Determines whether the specified <see cref="System.Object"/> is equal to the current <see cref="System.Object"/>.
    /// </summary>
    /// <returns>
    /// true if the specified <see cref="System.Object"/> is equal to the current <see cref="System.Object"/>; otherwise, false.
    /// </returns>
    /// <param name="obj">The <see cref="System.Object"/> to compare with the current <see cref="System.Object"/>. </param>
    public override bool Equals(object? obj)
    {
        return Equals(obj as CronExpression);
    }

    /// <summary>
    /// Serves as a hash function for a particular type.
    /// </summary>
    /// <returns>
    /// A hash code for the current <see cref="System.Object"/>.
    /// </returns>
    /// <filterpriority>2</filterpriority>
    public override int GetHashCode()
    {
        return HashCode.Combine(CronExpressionString, TimeZone);
    }
}

[StructLayout(LayoutKind.Auto)]
internal readonly record struct ValueAndPosition(int Value, int Position);

/// <summary>
/// Where one step of the next-fire-time search left off: the date it reached, and whether the search
/// has to start again from the top because that step moved a coarser field.
/// </summary>
/// <param name="RestartLoop">Indicate if the Next fire date progressor loop should restart</param>
/// <param name="Date">NextFireDate calculated progress result</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct NextFireTimeCursor(bool RestartLoop, DateTimeOffset? Date);

/// <summary>
/// Holds the allowed values of a single cron field as a bitmask.
/// </summary>
/// <remarks>
/// Values 0-63 (which covers every field except years) are stored in a single
/// <see cref="ulong" />, so membership, minimum and "next value at or after"
/// queries are O(1) bit operations with no allocation — the lever behind the
/// cron engine's speed. The '*' and '?' markers are kept as flags rather than
/// stored numerically. The years field is open-ended, so values above 63 fall
/// back to a <see cref="SortedSet{T}" />. The public surface is unchanged so the
/// next-fire-time algorithm and ToString summary are untouched.
/// </remarks>
internal sealed class CronField : IEnumerable<int>
{
    private ulong bits;                 // bit i set <=> value i is allowed, for i in [0, 63]
    private SortedSet<int>? overflow;   // values > 63 (years only); null in the common case
    private bool isAllSpec;             // '*'
    private bool isNoSpec;              // '?'

    public CronField()
    {
        Clear();
    }

    internal int Count
    {
        get
        {
            // A stored '*' or '?' marker counts as the single special value,
            // matching the previous single-value behaviour.
            if (isAllSpec || isNoSpec)
            {
                return 1;
            }

            return BitUtil.PopCount(bits) + (overflow?.Count ?? 0);
        }
    }

    internal int Min
    {
        get
        {
            if (isAllSpec || isNoSpec)
            {
                return 0;
            }

            if (bits != 0)
            {
                return BitUtil.TrailingZeroCount(bits);
            }

            if (overflow is { Count: > 0 })
            {
                return overflow.Min;
            }

            return 0;
        }
    }

    internal void Clear()
    {
        bits = 0;
        overflow = null;
        isAllSpec = false;
        isNoSpec = false;
    }

    /// <summary>
    /// The smallest value in <c>[start, end]</c> this field does <i>not</i> allow — the complement
    /// scan the next-non-matching-time search is built on.
    /// </summary>
    /// <remarks>
    /// A field holding the '*' or '?' marker allows every value, so it has no such value. The range
    /// asked for is always one field's own, which is at most 0-59, so the scan stays inside
    /// <see cref="bits" /> and never reaches the years overflow set.
    /// </remarks>
    /// <param name="start">The first value to consider.</param>
    /// <param name="end">The last value to consider.</param>
    /// <param name="missing">The smallest disallowed value, or 0 when there is none.</param>
    /// <returns><see langword="true" /> when the field skips a value in the range.</returns>
    internal bool TryGetFirstMissingValue(int start, int end, out int missing)
    {
        missing = 0;

        if (isAllSpec || isNoSpec || start > end)
        {
            return false;
        }

        ulong window = (end - start == 63 ? ~0UL : (1UL << (end - start + 1)) - 1) << start;
        ulong absent = ~bits & window;

        if (absent == 0)
        {
            return false;
        }

        missing = BitUtil.TrailingZeroCount(absent);
        return true;
    }

    /// <summary>
    /// Whether this field allows every value in <c>[start, end]</c>.
    /// </summary>
    internal bool CoversRange(int start, int end)
    {
        return !TryGetFirstMissingValue(start, end, out _);
    }

    internal bool TryGetMinValueStartingFrom(int start, out int min)
    {
        min = 0;

        if (isAllSpec)
        {
            min = start;
            return true;
        }

        if (isNoSpec)
        {
            // '?' was stored as the sentinel value 98; preserve that behaviour.
            if (CronExpressionConstants.NoSpec >= start)
            {
                min = CronExpressionConstants.NoSpec;
                return true;
            }

            return false;
        }

        if (bits != 0)
        {
            // In-range values (every field except years): O(1) bit scan.
            return BitUtil.TryGetMinValueStartingFrom(bits, start, out min);
        }

        if (overflow is not null)
        {
            // Years: open-ended range, kept on the sorted-set path.
            min = overflow.Min;

            if (overflow.Contains(start))
            {
                min = start;
                return true;
            }

            if (overflow.Max < start)
            {
                return false;
            }

            if (overflow.Min >= start)
            {
                return true;
            }

            var view = overflow.GetViewBetween(start, int.MaxValue);
            if (view.Count > 0)
            {
                min = view.Min;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Returns the field's values as a bitmask, where bit <c>i</c> set means value <c>i</c> is
    /// allowed. Meaningful for either day field - day-of-month 1-31 and day-of-week 1-7 both fit
    /// in a <see cref="uint" /> - and the '*'/'?' markers are flags, so they never produce bits.
    /// </summary>
    internal uint GetDayBits()
    {
        return unchecked((uint) bits);
    }

    public void Add(int value)
    {
        if (value == CronExpressionConstants.AllSpec)
        {
            isAllSpec = true;
            return;
        }

        if (value == CronExpressionConstants.NoSpec)
        {
            isNoSpec = true;
            return;
        }

        if ((uint) value <= 63)
        {
            bits |= 1UL << value;
        }
        else
        {
            (overflow ??= []).Add(value);
        }
    }

    public bool Contains(int value)
    {
        if (value == CronExpressionConstants.AllSpec)
        {
            return isAllSpec;
        }

        if (value == CronExpressionConstants.NoSpec)
        {
            return isNoSpec;
        }

        // A concrete value matches when the field is a wildcard/no-spec marker
        // (preserving the previous behaviour) or when its bit is set.
        if (isAllSpec || isNoSpec)
        {
            return true;
        }

        if ((uint) value <= 63)
        {
            return (bits & (1UL << value)) != 0;
        }

        return overflow is not null && overflow.Contains(value);
    }

    public IEnumerator<int> GetEnumerator()
    {
        // Yield the marker sentinel for '*'/'?' exactly as before, so callers
        // that enumerate the field (e.g. ToString, CalculateDaysOfMonth) are
        // unaffected.
        if (isAllSpec)
        {
            yield return CronExpressionConstants.AllSpec;
            yield break;
        }

        if (isNoSpec)
        {
            yield return CronExpressionConstants.NoSpec;
            yield break;
        }

        ulong remaining = bits;
        while (remaining != 0)
        {
            int value = BitUtil.TrailingZeroCount(remaining);
            yield return value;
            remaining &= remaining - 1; // clear lowest set bit
        }

        if (overflow is not null)
        {
            foreach (var value in overflow)
            {
                yield return value;
            }
        }
    }

    IEnumerator IEnumerable.GetEnumerator()
    {
        return GetEnumerator();
    }
}
