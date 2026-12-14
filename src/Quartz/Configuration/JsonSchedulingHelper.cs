using System.Globalization;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

using Quartz.Impl;
using Quartz.Extensibility;
using Quartz.Util;

namespace Quartz.Configuration;

/// <summary>
/// Reads scheduling directives and job and trigger definitions from an <see cref="IConfiguration"/>
/// section.
/// </summary>
/// <remarks>
/// The directives are configuration and land on <see cref="QuartzOptions.Scheduling"/>; the jobs and
/// triggers are content and become a registration of their own, like every other way of adding them.
/// </remarks>
internal static class JsonSchedulingHelper
{
    internal static void ConfigureOptionsFromConfiguration(
        IServiceCollection services,
        IConfiguration configuration,
        string? optionsName = null)
    {
        var scheduleSection = configuration.GetSection("Schedule");
        var schedulingSection = configuration.GetSection("Scheduling");
        if (!scheduleSection.Exists() && !schedulingSection.Exists())
        {
            return;
        }

        var name = optionsName ?? Options.DefaultName;

        // Bind Scheduling directives (OverwriteExistingData, IgnoreDuplicates, etc.)
        if (schedulingSection.Exists())
        {
            services.Configure<QuartzOptions>(name, options => BindSchedulingOptions(schedulingSection, options.Scheduling));
        }

        // Read jobs and triggers from the Schedule section
        if (scheduleSection.Exists())
        {
            SchedulerContent.Register(services, name, serviceProvider => ReadContent(serviceProvider, name, scheduleSection));
        }
    }

    /// <summary>
    /// The jobs, triggers and switched-off triggers a <c>Schedule</c> section declares, read as the scheduler
    /// is built.
    /// </summary>
    private static SchedulerContent ReadContent(IServiceProvider serviceProvider, string name, IConfigurationSection scheduleSection)
    {
        QuartzOptions options = serviceProvider.GetRequiredService<IOptionsMonitor<QuartzOptions>>().Get(name);
        ITypeLoader typeLoader = ResolveTypeLoader(serviceProvider);

        // The clock this scheduler runs on, resolved the same way every other part of it is. A
        // trigger declared in configuration is anchored to it and carries it, so a scheduler on a
        // test clock reads its JSON triggers on that clock rather than on the wall clock.
        TimeProvider timeProvider = serviceProvider.GetSchedulerTimeProvider(
            string.IsNullOrEmpty(name) ? null : name);

        SchedulerContent content = new();
        foreach (IJobDetail job in ReadJobs(scheduleSection.GetSection("Jobs"), typeLoader))
        {
            content.Add(job);
        }

        List<SwitchedOffTrigger> switchedOff = [];
        foreach ((ITrigger trigger, ExistingTriggerHandling handling) in ReadTriggers(scheduleSection.GetSection("Triggers"), timeProvider, switchedOff))
        {
            content.Add(trigger, handling);
        }

        foreach (SwitchedOffTrigger trigger in switchedOff)
        {
            content.Add(trigger);
        }

        return content;
    }

    internal static List<IJobDetail> ReadJobs(IConfigurationSection jobsSection, ITypeLoader typeLoader)
    {
        var jobs = new List<IJobDetail>();

        if (!jobsSection.Exists())
        {
            return jobs;
        }

        foreach (var jobSection in jobsSection.GetChildren())
        {
            var name = jobSection[nameof(JsonJobDefinition.Name)];
            var jobTypeName = jobSection[nameof(JsonJobDefinition.JobType)];

            if (string.IsNullOrWhiteSpace(name))
            {
                throw new SchedulerConfigException("JSON job definition is missing required 'Name' property.");
            }

            if (string.IsNullOrWhiteSpace(jobTypeName))
            {
                throw new SchedulerConfigException($"JSON job definition '{name}' is missing required 'JobType' property.");
            }

            var group = NormalizeEmpty(jobSection[nameof(JsonJobDefinition.Group)]);
            var description = jobSection[nameof(JsonJobDefinition.Description)];
            var durable = ParseBool(jobSection[nameof(JsonJobDefinition.Durable)]);
            var recover = ParseBool(jobSection[nameof(JsonJobDefinition.Recover)]);

            // Resolved now, through the scheduler's loader, so a name that loads nothing fails at startup;
            // JobType.Resolve hands the loaded type on with the annotation OfType asks for.
            var jobType = JobType.Resolve(jobTypeName!, typeLoader)
                ?? throw new SchedulerConfigException($"JSON job definition '{name}': could not load type '{jobTypeName}'.");

            var builder = JobBuilder.Create().OfType(jobType);
            if (group is not null)
            {
                builder.WithIdentity(name!, group);
            }
            else
            {
                builder.WithIdentity(name!);
            }

            var jobDetail = builder
                .WithDescription(description)
                .StoreDurably(durable)
                .RequestRecovery(recover)
                .Build();

            var dataMapSection = jobSection.GetSection(nameof(JsonJobDefinition.JobDataMap));
            if (dataMapSection.Exists())
            {
                foreach (var entry in dataMapSection.GetChildren())
                {
                    if (entry.Value is null)
                    {
                        throw new SchedulerConfigException($"JSON job '{name}': JobDataMap key '{entry.Key}' has a non-string value. Only string values are supported.");
                    }
                    jobDetail.JobDataMap[entry.Key] = entry.Value;
                }
            }

            jobs.Add(jobDetail);
        }

        return jobs;
    }

    /// <summary>
    /// Reads the trigger definitions out of a <c>Schedule:Triggers</c> section.
    /// </summary>
    /// <param name="triggersSection">The section holding one child per trigger.</param>
    /// <param name="timeProvider">
    /// The clock the scheduler these triggers belong to runs on. It answers "now" for a trigger that was
    /// given no start time and for one given <c>StartTimeSecondsInFuture</c>, and it is the clock each
    /// built trigger keeps for its own misfire and retry arithmetic.
    /// </param>
    /// <param name="switchedOff">
    /// Receives each trigger whose schedule string is <c>-</c>, which is not built: see
    /// <see cref="NotSwitchedOff" />.
    /// </param>
    /// <returns>
    /// Each trigger, with what a start does with it when its key is stored: its <c>ExistingTriggerHandling</c>,
    /// <see cref="ExistingTriggerHandling.Default" /> where it says none.
    /// </returns>
    internal static List<(ITrigger Trigger, ExistingTriggerHandling Handling)> ReadTriggers(IConfigurationSection triggersSection, TimeProvider timeProvider, List<SwitchedOffTrigger> switchedOff)
    {
        var triggers = new List<(ITrigger Trigger, ExistingTriggerHandling Handling)>();

        if (!triggersSection.Exists())
        {
            return triggers;
        }

        foreach (IConfigurationSection triggerSection in NotSwitchedOff(triggersSection, switchedOff))
        {
            var name = triggerSection[nameof(JsonTriggerDefinition.Name)];
            var jobName = triggerSection[nameof(JsonTriggerDefinition.JobName)];

            if (string.IsNullOrWhiteSpace(name))
            {
                throw new SchedulerConfigException("JSON trigger definition is missing required 'Name' property.");
            }

            if (string.IsNullOrWhiteSpace(jobName))
            {
                throw new SchedulerConfigException($"JSON trigger definition '{name}' is missing required 'JobName' property.");
            }

            var group = NormalizeEmpty(triggerSection[nameof(JsonTriggerDefinition.Group)]);
            var jobGroup = NormalizeEmpty(triggerSection[nameof(JsonTriggerDefinition.JobGroup)]);
            var description = triggerSection[nameof(JsonTriggerDefinition.Description)];
            var calendarName = NormalizeEmpty(triggerSection[nameof(JsonTriggerDefinition.CalendarName)]);
            var executionGroup = NormalizeEmpty(triggerSection[nameof(JsonTriggerDefinition.ExecutionGroup)]);
            var retryPolicy = ParseRetryPolicy(NormalizeEmpty(triggerSection[nameof(JsonTriggerDefinition.RetryPolicy)]), name);
            PreferredNode preferredNode = SchedulingFileValues.ReadPreferredNode(NormalizeEmpty(triggerSection[nameof(JsonTriggerDefinition.PreferredNode)]), $"JSON trigger '{name}'");
            IConfigurationSection continuesAfterSection = triggerSection.GetSection(nameof(JsonTriggerDefinition.ContinuesAfter));
            Continuation continuation = SchedulingFileValues.ReadContinuation(
                NormalizeEmpty(continuesAfterSection[nameof(JsonTriggerKey.Name)]),
                NormalizeEmpty(continuesAfterSection[nameof(JsonTriggerKey.Group)]),
                NormalizeEmpty(triggerSection[nameof(JsonTriggerDefinition.ContinuationCondition)]),
                $"JSON trigger '{name}'");
            OverlapPolicy overlapPolicy = SchedulingFileValues.ReadOverlapPolicy(NormalizeEmpty(triggerSection[nameof(JsonTriggerDefinition.OverlapPolicy)]), $"JSON trigger '{name}'");
            TimeSpan? misfireThreshold = SchedulingFileValues.ReadMisfireThreshold(NormalizeEmpty(triggerSection[nameof(JsonTriggerDefinition.MisfireThreshold)]), $"JSON trigger '{name}'");
            TimeSpan? jobTimeout = SchedulingFileValues.ReadJobTimeout(NormalizeEmpty(triggerSection[nameof(JsonTriggerDefinition.JobTimeout)]), $"JSON trigger '{name}'");
            ExistingTriggerHandling existingTriggerHandling = ParseExistingTriggerHandling(
                NormalizeEmpty(triggerSection[nameof(JsonTriggerDefinition.ExistingTriggerHandling)]),
                $"JSON trigger '{name}'");
            var priorityStr = triggerSection[nameof(JsonTriggerDefinition.Priority)];
            var startTimeStr = triggerSection[nameof(JsonTriggerDefinition.StartTime)];
            var startTimeFutureStr = triggerSection[nameof(JsonTriggerDefinition.StartTimeSecondsInFuture)];
            var endTimeStr = triggerSection[nameof(JsonTriggerDefinition.EndTime)];

            if (startTimeStr is not null && startTimeFutureStr is not null)
            {
                throw new SchedulerConfigException($"JSON trigger '{name}': 'StartTime' and 'StartTimeSecondsInFuture' are mutually exclusive.");
            }

            var priority = TriggerConstants.DefaultPriority;
            if (priorityStr is not null)
            {
                if (!int.TryParse(priorityStr, CultureInfo.InvariantCulture, out priority))
                {
                    throw new SchedulerConfigException($"JSON trigger '{name}': invalid Priority value '{priorityStr}'.");
                }
            }

            DateTimeOffset startTime = timeProvider.GetUtcNow();
            if (startTimeStr is not null)
            {
                if (!DateTimeOffset.TryParse(startTimeStr, CultureInfo.InvariantCulture, DateTimeStyles.None, out startTime))
                {
                    throw new SchedulerConfigException($"JSON trigger '{name}': invalid StartTime value '{startTimeStr}'.");
                }
            }
            else if (startTimeFutureStr is not null)
            {
                if (!int.TryParse(startTimeFutureStr, CultureInfo.InvariantCulture, out var seconds))
                {
                    throw new SchedulerConfigException($"JSON trigger '{name}': invalid StartTimeSecondsInFuture value '{startTimeFutureStr}'.");
                }
                startTime = startTime.AddSeconds(seconds);
            }

            DateTimeOffset? endTime = null;
            if (endTimeStr is not null)
            {
                if (!DateTimeOffset.TryParse(endTimeStr, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                {
                    throw new SchedulerConfigException($"JSON trigger '{name}': invalid EndTime value '{endTimeStr}'.");
                }
                endTime = parsed;
            }

            var schedule = BuildSchedule(triggerSection, name!);

            var triggerBuilder = TriggerBuilder.Create(timeProvider);
            if (group is not null)
            {
                triggerBuilder.WithIdentity(name!, group);
            }
            else
            {
                triggerBuilder.WithIdentity(name!);
            }

            if (jobGroup is not null)
            {
                triggerBuilder.ForJob(jobName!, jobGroup);
            }
            else
            {
                triggerBuilder.ForJob(jobName!);
            }

            if (continuation.Parent is { } continuationParent)
            {
                triggerBuilder.StartAfter(continuationParent, continuation.When);
            }

            if (misfireThreshold is { } threshold)
            {
                triggerBuilder.WithMisfireThreshold(threshold);
            }

            triggerBuilder.WithJobTimeout(jobTimeout);

            var trigger = (IMutableTrigger) triggerBuilder
                .WithDescription(description)
                .StartAt(startTime)
                .EndAt(endTime)
                .WithPriority(priority)
                .WithCalendarName(calendarName)
                // Literal: a file names the group it means, and its job data is added after Build.
                .WithExecutionGroup(executionGroup is null ? null : ExecutionGroupTemplate.Escape(executionGroup))
                .WithRetryPolicy(retryPolicy)
                .WithPreferredNode(preferredNode)
                .WithOverlapPolicy(overlapPolicy)
                .WithSchedule(schedule)
                .Build();

            var dataMapSection = triggerSection.GetSection(nameof(JsonTriggerDefinition.JobDataMap));
            if (dataMapSection.Exists())
            {
                foreach (var entry in dataMapSection.GetChildren())
                {
                    if (entry.Value is null)
                    {
                        throw new SchedulerConfigException($"JSON trigger '{name}': JobDataMap key '{entry.Key}' has a non-string value. Only string values are supported.");
                    }
                    trigger.JobDataMap[entry.Key] = entry.Value;
                }
            }

            triggers.Add((trigger, existingTriggerHandling));
        }

        return triggers;
    }

    /// <summary>
    /// The schedule strings a <c>-</c> switches a trigger off in: the cron expression, the simple interval
    /// and the recurrence rule, as a declared trigger's <c>ConfigurationKey</c> value does.
    /// </summary>
    private static readonly (string Schedule, string Value)[] ScheduleStrings =
    [
        (nameof(JsonTriggerDefinition.Cron), nameof(JsonCronSchedule.Expression)),
        (nameof(JsonTriggerDefinition.Simple), nameof(JsonSimpleSchedule.Interval)),
        (nameof(JsonTriggerDefinition.Recurrence), nameof(JsonRecurrenceSchedule.Rule)),
    ];

    /// <summary>
    /// The trigger sections to build: every one but those whose schedule string switches it off, which are
    /// added to <paramref name="switchedOff" /> instead.
    /// </summary>
    /// <remarks>
    /// A switched-off trigger is not read past its identity, so nothing else about it has to be valid. One
    /// that names no trigger or no job is handed on, for <see cref="ReadTriggers" /> to refuse as it refuses
    /// any other.
    /// </remarks>
    private static List<IConfigurationSection> NotSwitchedOff(IConfigurationSection triggersSection, List<SwitchedOffTrigger> switchedOff)
    {
        List<IConfigurationSection> scheduled = [];
        foreach (IConfigurationSection triggerSection in triggersSection.GetChildren())
        {
            string? name = NormalizeEmpty(triggerSection[nameof(JsonTriggerDefinition.Name)]);
            string? jobName = NormalizeEmpty(triggerSection[nameof(JsonTriggerDefinition.JobName)]);

            if (name is null || jobName is null || SwitchedOffBy(triggerSection) is not { } source)
            {
                scheduled.Add(triggerSection);
                continue;
            }

            string group = NormalizeEmpty(triggerSection[nameof(JsonTriggerDefinition.Group)]) ?? TriggerKey.DefaultGroup;
            string jobGroup = NormalizeEmpty(triggerSection[nameof(JsonTriggerDefinition.JobGroup)]) ?? JobKey.DefaultGroup;
            switchedOff.Add(new SwitchedOffTrigger(new TriggerKey(name, group), new JobKey(jobName, jobGroup), source));
        }

        return scheduled;
    }

    /// <summary>
    /// The path of the schedule string that switches this trigger off, or <see langword="null" /> when none
    /// does.
    /// </summary>
    private static string? SwitchedOffBy(IConfigurationSection triggerSection)
    {
        foreach ((string schedule, string value) in ScheduleStrings)
        {
            IConfigurationSection setting = triggerSection.GetSection(schedule).GetSection(value);
            if (ConfiguredSchedule.IsSwitchedOff(setting.Value))
            {
                return setting.Path;
            }
        }

        return null;
    }

    private static IScheduleBuilder BuildSchedule(IConfigurationSection triggerSection, string triggerName)
    {
        var simpleSection = triggerSection.GetSection(nameof(JsonTriggerDefinition.Simple));
        var cronSection = triggerSection.GetSection(nameof(JsonTriggerDefinition.Cron));
        var calendarSection = triggerSection.GetSection(nameof(JsonTriggerDefinition.CalendarInterval));
        var dailySection = triggerSection.GetSection(nameof(JsonTriggerDefinition.DailyTimeInterval));
        var recurrenceSection = triggerSection.GetSection(nameof(JsonTriggerDefinition.Recurrence));

        var scheduleCount = 0;
        if (simpleSection.Exists()) scheduleCount++;
        if (cronSection.Exists()) scheduleCount++;
        if (calendarSection.Exists()) scheduleCount++;
        if (dailySection.Exists()) scheduleCount++;
        if (recurrenceSection.Exists()) scheduleCount++;

        if (scheduleCount == 0)
        {
            throw new SchedulerConfigException(
                $"JSON trigger '{triggerName}' must specify exactly one schedule type: Simple, Cron, CalendarInterval, DailyTimeInterval, or Recurrence.");
        }

        if (scheduleCount > 1)
        {
            throw new SchedulerConfigException(
                $"JSON trigger '{triggerName}' has multiple schedule types. Specify exactly one: Simple, Cron, CalendarInterval, DailyTimeInterval, or Recurrence.");
        }

        if (simpleSection.Exists()) return BuildSimpleSchedule(simpleSection);
        if (cronSection.Exists()) return BuildCronSchedule(cronSection, triggerName);
        if (calendarSection.Exists()) return BuildCalendarIntervalSchedule(calendarSection);
        if (recurrenceSection.Exists()) return BuildRecurrenceSchedule(recurrenceSection, triggerName);
        return BuildDailyTimeIntervalSchedule(dailySection);
    }

    private static SimpleScheduleBuilder BuildSimpleSchedule(IConfigurationSection section)
    {
        var intervalStr = section[nameof(JsonSimpleSchedule.Interval)];
        var repeatCountStr = section[nameof(JsonSimpleSchedule.RepeatCount)];

        var interval = intervalStr is not null ? SafeParseTimeSpan(intervalStr, "Simple.Interval") : TimeSpan.Zero;
        var repeatCount = repeatCountStr is not null ? SafeParseInt(repeatCountStr, "Simple.RepeatCount") : 0;

        var builder = SimpleScheduleBuilder.Create()
            .WithInterval(interval)
            .WithRepeatCount(repeatCount)
            .MeasureIntervalFromCompletion(ParseBool(section[nameof(JsonSimpleSchedule.MeasureIntervalFromCompletion)], "Simple.MeasureIntervalFromCompletion"));

        var misfireInstruction = section[nameof(JsonSimpleSchedule.MisfireInstruction)];
        if (misfireInstruction is not null)
        {
            builder.WithMisfireInstruction((SimpleTriggerMisfireInstruction) MisfireInstructionNames.Resolve(TriggerFamily.Simple, misfireInstruction));
        }

        return builder;
    }

    private static CronScheduleBuilder BuildCronSchedule(IConfigurationSection section, string triggerName)
    {
        var expression = section[nameof(JsonCronSchedule.Expression)];
        if (string.IsNullOrWhiteSpace(expression))
        {
            throw new SchedulerConfigException($"JSON trigger '{triggerName}': Cron schedule is missing required 'Expression' property.");
        }

        var timeZoneStr = section[nameof(JsonCronSchedule.TimeZone)];
        var tz = timeZoneStr is not null ? TimeZones.FindById(timeZoneStr) : null;

        CronScheduleBuilder builder;
        try
        {
            builder = CronScheduleBuilder.Create(expression!);
        }
        catch (Exception ex)
        {
            throw new SchedulerConfigException($"JSON trigger '{triggerName}': invalid cron expression '{expression}'. {ex.Message}", ex);
        }

        if (tz is not null)
        {
            builder.InTimeZone(tz);
        }

        var misfireInstruction = section[nameof(JsonCronSchedule.MisfireInstruction)];
        if (misfireInstruction is not null)
        {
            builder.WithMisfireInstruction((CronTriggerMisfireInstruction) MisfireInstructionNames.Resolve(TriggerFamily.Cron, misfireInstruction));
        }

        return builder;
    }

    /// <summary>
    /// Reads a recurrence schedule, whose rule is the whole of the repetition and whose anchor is the
    /// trigger's own start time.
    /// </summary>
    /// <remarks>
    /// The rule is validated here rather than at the first firing, for the reason a cron expression is:
    /// a schedule file that names a rule nobody can parse is a mistake to report while the application
    /// is still starting.
    /// </remarks>
    private static RecurrenceScheduleBuilder BuildRecurrenceSchedule(IConfigurationSection section, string triggerName)
    {
        var rule = section[nameof(JsonRecurrenceSchedule.Rule)];
        if (string.IsNullOrWhiteSpace(rule))
        {
            throw new SchedulerConfigException($"JSON trigger '{triggerName}': Recurrence schedule is missing required 'Rule' property.");
        }

        RecurrenceScheduleBuilder builder;
        try
        {
            builder = RecurrenceScheduleBuilder.Create(rule!);
        }
        catch (Exception ex)
        {
            throw new SchedulerConfigException($"JSON trigger '{triggerName}': invalid recurrence rule '{rule}'. {ex.Message}", ex);
        }

        var timeZoneStr = section[nameof(JsonRecurrenceSchedule.TimeZone)];
        if (timeZoneStr is not null)
        {
            builder.InTimeZone(TimeZones.FindById(timeZoneStr));
        }

        var misfireInstruction = section[nameof(JsonRecurrenceSchedule.MisfireInstruction)];
        if (misfireInstruction is not null)
        {
            builder.WithMisfireInstruction((RecurrenceTriggerMisfireInstruction) MisfireInstructionNames.Resolve(TriggerFamily.Recurrence, misfireInstruction));
        }

        return builder;
    }

    private static CalendarIntervalScheduleBuilder BuildCalendarIntervalSchedule(IConfigurationSection section)
    {
        var intervalStr = section[nameof(JsonCalendarIntervalSchedule.RepeatInterval)];
        var unitStr = section[nameof(JsonCalendarIntervalSchedule.RepeatIntervalUnit)];

        var interval = intervalStr is not null ? SafeParseInt(intervalStr, "CalendarInterval.RepeatInterval") : 1;
        var unit = unitStr is not null ? SafeParseEnum<IntervalUnit>(unitStr, "CalendarInterval.RepeatIntervalUnit") : IntervalUnit.Day;

        var builder = CalendarIntervalScheduleBuilder.Create().WithInterval(interval, unit);

        var misfireInstruction = section[nameof(JsonCalendarIntervalSchedule.MisfireInstruction)];
        if (misfireInstruction is not null)
        {
            builder.WithMisfireInstruction((CalendarIntervalTriggerMisfireInstruction) MisfireInstructionNames.Resolve(TriggerFamily.CalendarInterval, misfireInstruction));
        }

        return builder;
    }

    private static DailyTimeIntervalScheduleBuilder BuildDailyTimeIntervalSchedule(IConfigurationSection section)
    {
        var intervalStr = section[nameof(JsonDailyTimeIntervalSchedule.RepeatInterval)];
        var unitStr = section[nameof(JsonDailyTimeIntervalSchedule.RepeatIntervalUnit)];
        var repeatCountStr = section[nameof(JsonDailyTimeIntervalSchedule.RepeatCount)];
        var startTodStr = section[nameof(JsonDailyTimeIntervalSchedule.StartTimeOfDay)];
        var endTodStr = section[nameof(JsonDailyTimeIntervalSchedule.EndTimeOfDay)];
        var timeZoneStr = section[nameof(JsonDailyTimeIntervalSchedule.TimeZone)];

        var interval = intervalStr is not null ? SafeParseInt(intervalStr, "DailyTimeInterval.RepeatInterval") : 1;
        var unit = unitStr is not null ? SafeParseEnum<IntervalUnit>(unitStr, "DailyTimeInterval.RepeatIntervalUnit") : IntervalUnit.Minute;

        var builder = DailyTimeIntervalScheduleBuilder.Create().WithInterval(interval, unit);

        if (repeatCountStr is not null)
        {
            builder.WithRepeatCount(SafeParseInt(repeatCountStr, "DailyTimeInterval.RepeatCount"));
        }

        if (startTodStr is not null)
        {
            builder.StartingDailyAt(ParseTimeOfDay(startTodStr));
        }

        if (endTodStr is not null)
        {
            builder.EndingDailyAt(ParseTimeOfDay(endTodStr));
        }

        var daysSection = section.GetSection(nameof(JsonDailyTimeIntervalSchedule.DaysOfWeek));
        if (daysSection.Exists())
        {
            var days = new HashSet<DayOfWeek>();
            foreach (var day in daysSection.GetChildren())
            {
                if (day.Value is not null)
                {
                    days.Add(SafeParseEnum<DayOfWeek>(day.Value, "DailyTimeInterval.DaysOfWeek"));
                }
            }

            if (days.Count > 0)
            {
                builder.OnDaysOfTheWeek(days);
            }
        }

        if (timeZoneStr is not null)
        {
            builder.InTimeZone(TimeZones.FindById(timeZoneStr));
        }

        var misfireInstruction = section[nameof(JsonDailyTimeIntervalSchedule.MisfireInstruction)];
        if (misfireInstruction is not null)
        {
            var instruction = (DailyTimeIntervalTriggerMisfireInstruction) MisfireInstructionNames.Resolve(TriggerFamily.DailyTimeInterval, misfireInstruction);
            if (Enum.IsDefined(instruction))
            {
                builder.WithMisfireInstruction(instruction);
            }
        }

        return builder;
    }

    private static TimeOnly ParseTimeOfDay(string value)
    {
        if (!TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out var timeSpan))
        {
            throw new SchedulerConfigException($"Invalid TimeOfDay value '{value}'. Expected format 'HH:mm:ss'.");
        }

        if (timeSpan < TimeSpan.Zero || timeSpan >= TimeSpan.FromHours(24))
        {
            throw new SchedulerConfigException($"TimeOfDay value '{value}' is out of range. Must be between 00:00:00 and 23:59:59.");
        }
        if (timeSpan.Milliseconds != 0 || timeSpan.Ticks % TimeSpan.TicksPerMillisecond != 0)
        {
            throw new SchedulerConfigException($"TimeOfDay value '{value}' must not contain fractional seconds.");
        }
        return new TimeOnly(timeSpan.Hours, timeSpan.Minutes, timeSpan.Seconds);
    }

    private static bool ParseBool(string? value, string context = "")
    {
        if (value is null) return false;
        if (bool.TryParse(value, out var result)) return result;
        throw new SchedulerConfigException($"Invalid boolean value '{value}'{(context.Length > 0 ? " for " + context : "")}.");
    }

    private static int SafeParseInt(string value, string context)
    {
        if (int.TryParse(value, CultureInfo.InvariantCulture, out var result)) return result;
        throw new SchedulerConfigException($"Invalid integer value '{value}' for {context}.");
    }

    private static TimeSpan SafeParseTimeSpan(string value, string context)
    {
        if (TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out var result)) return result;
        throw new SchedulerConfigException($"Invalid TimeSpan value '{value}' for {context}.");
    }

    private static T SafeParseEnum<T>(string value, string context) where T : struct, Enum
    {
        if (Enum.TryParse<T>(value, ignoreCase: true, out var result)) return result;
        throw new SchedulerConfigException($"Invalid {typeof(T).Name} value '{value}' for {context}.");
    }

    /// <summary>
    /// The <see cref="ITypeLoader"/> the job types in a <c>Quartz:Schedule</c> section are resolved
    /// through: the container's, which is the one <c>UseTypeLoader&lt;T&gt;()</c> and a
    /// <c>quartz.scheduler.typeLoadHelper.type</c> key both replace.
    /// </summary>
    /// <remarks>
    /// The key is read once, by the property bridge, while the service collection is open; it used to be
    /// read a second time here, from the deferred property bag, and resolved by reflection of its own. A
    /// loader named only through deferred <see cref="QuartzOptions.Properties" /> could never have been
    /// registered - the bridge recovers configuration from that bag, never registrations - so the
    /// container's loader was already the only answer that could be right.
    /// </remarks>
    private static ITypeLoader ResolveTypeLoader(IServiceProvider serviceProvider)
    {
        return serviceProvider.GetService<ITypeLoader>() ?? new SimpleTypeLoader();
    }

    /// <summary>
    /// Binds values from the <c>Scheduling</c> configuration section into a <see cref="SchedulingOptions"/> instance.
    /// </summary>
    private static void BindSchedulingOptions(IConfigurationSection section, SchedulingOptions scheduling)
    {
        var overwrite = section[nameof(SchedulingOptions.OverwriteExistingData)];
        if (overwrite is not null)
        {
            scheduling.OverwriteExistingData = ParseBool(overwrite, nameof(SchedulingOptions.OverwriteExistingData));
        }

        var ignoreDups = section[nameof(SchedulingOptions.IgnoreDuplicates)];
        if (ignoreDups is not null)
        {
            scheduling.IgnoreDuplicates = ParseBool(ignoreDups, nameof(SchedulingOptions.IgnoreDuplicates));
        }

        var relative = section[nameof(SchedulingOptions.ScheduleTriggerRelativeToReplacedTrigger)];
        if (relative is not null)
        {
            scheduling.ScheduleTriggerRelativeToReplacedTrigger = ParseBool(relative, nameof(SchedulingOptions.ScheduleTriggerRelativeToReplacedTrigger));
        }

        if (NormalizeEmpty(section[nameof(SchedulingOptions.ExistingTriggers)]) is { } existingTriggers)
        {
            scheduling.ExistingTriggers = ParseExistingTriggerHandling(existingTriggers, $"Quartz:Scheduling:{nameof(SchedulingOptions.ExistingTriggers)}");
        }

        // An array, appended to rather than replaced: a group a callback or the flat key already listed is
        // listed once.
        foreach (IConfigurationSection group in section.GetSection(nameof(SchedulingOptions.PruneUndeclaredInGroups)).GetChildren())
        {
            if (group.Value is { } name && !scheduling.PruneUndeclaredInGroups.Contains(name, StringComparer.Ordinal))
            {
                scheduling.PruneUndeclaredInGroups.Add(name);
            }
        }
    }

    private static string? NormalizeEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    /// <summary>
    /// Reads an <see cref="ExistingTriggerHandling" /> by name, any case, <see cref="ExistingTriggerHandling.Default" />
    /// when there is none.
    /// </summary>
    /// <remarks>
    /// Checked against the defined values, as the flat key is: <see cref="Enum.TryParse{TEnum}(string, bool, out TEnum)" />
    /// takes any number, and <c>7</c> would otherwise reach the start as a handling nobody defined.
    /// </remarks>
    private static ExistingTriggerHandling ParseExistingTriggerHandling(string? value, string context)
    {
        if (value is null)
        {
            return ExistingTriggerHandling.Default;
        }

        if (!Enum.TryParse(value, ignoreCase: true, out ExistingTriggerHandling handling) || !Enum.IsDefined(handling))
        {
            throw new SchedulerConfigException(
                $"Invalid {nameof(ExistingTriggerHandling)} value '{value}' for {context}: expected {string.Join(", ", Enum.GetNames<ExistingTriggerHandling>())}.");
        }

        return handling;
    }

    /// <summary>
    /// Reads a retry policy out of configuration, refusing one that cannot be read rather than
    /// silently scheduling a trigger that will never retry.
    /// </summary>
    private static RetryPolicy? ParseRetryPolicy(string? value, string triggerName)
    {
        return SchedulingFileValues.ReadRetryPolicy(value, $"JSON trigger '{triggerName}'");
    }
}
