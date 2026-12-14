/*
 * Copyright 2001-2010 Terracotta, Inc.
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

using System.Globalization;
using System.Xml;
using System.Xml.Schema;

using Microsoft.Extensions.Logging;

using Quartz.Core;
using Quartz.Extensibility;
using Quartz.Impl.Triggers;
using Quartz.Util;

namespace Quartz.Xml;

/// <summary>
/// Parses an XML file that declares Jobs and their schedules (Triggers).
/// </summary>
/// <remarks>
/// <para>
/// The xml document must conform to the format defined in "job_scheduling_data_2_0.xsd"
/// </para>
///
/// <para>
/// After creating an instance of this class, you should call one of the <see cref="ProcessFile(CancellationToken)" />
/// functions, after which you may call the ScheduledJobs()
/// function to get a handle to the defined Jobs and Triggers, which can then be
/// scheduled with the <see cref="IScheduler" />. Alternatively, you could call
/// the <see cref="ProcessFileAndScheduleJobs(Quartz.IScheduler, CancellationToken)" /> function to do all of this
/// in one step.
/// </para>
///
/// <para>
/// The same instance can be used again and again, with the list of defined Jobs
/// being cleared each time you call a <see cref="ProcessFile(CancellationToken)" /> method,
/// however a single instance is not thread-safe.
/// </para>
/// </remarks>
/// <author><a href="mailto:bonhamcm@thirdeyeconsulting.com">Chris Bonham</a></author>
/// <author>James House</author>
/// <author>Marko Lahma (.NET)</author>
/// <author>Christian Krumm (.NET Bugfix)</author>
internal class XmlSchedulingDataProcessor
{
    public const string QuartzXmlFileName = "quartz_jobs.xml";
    public const string QuartzXsdResourceName = "Quartz.Xml.job_scheduling_data_2_0.xsd";

    private const string DirectivesDoNotApply =
        "The ignore-duplicates and overwrite-existing-data directives describe how the file relates to "
        + "the scheduler, so neither of them suppresses this.";

    // pre-processing commands
    private readonly List<string> jobGroupsToDelete = new List<string>();
    private readonly List<string> triggerGroupsToDelete = new List<string>();
    private readonly List<JobKey> jobsToDelete = new List<JobKey>();
    private readonly List<TriggerKey> triggersToDelete = new List<TriggerKey>();

    // scheduling commands
    private readonly List<IJobDetail> loadedJobs = new List<IJobDetail>();
    private readonly List<ITrigger> loadedTriggers = new List<ITrigger>();

    // the keys accepted so far from the document being processed, so that a key declared twice in
    // one document is caught before the second definition silently overwrites the first
    private readonly HashSet<JobKey> loadedJobKeys = new HashSet<JobKey>();
    private readonly HashSet<TriggerKey> loadedTriggerKeys = new HashSet<TriggerKey>();

    // directives
    private readonly List<Exception> validationExceptions = new List<Exception>();

    private readonly List<string> jobGroupsToNeverDelete = new List<string>();
    private readonly List<string> triggerGroupsToNeverDelete = new List<string>();

    private readonly ILogger logger;
    private readonly TimeProvider timeProvider;

    /// <summary>
    /// Constructor for XmlSchedulingDataProcessor.
    /// </summary>
    public XmlSchedulingDataProcessor(
        ILogger<XmlSchedulingDataProcessor> logger,
        ITypeLoader typeLoader,
        TimeProvider timeProvider)
        : this((ILogger) logger, typeLoader, timeProvider)
    {
    }

    /// <summary>
    /// Constructor for a derived processor, which logs under its own category.
    /// </summary>
    /// <remarks>
    /// Every message this class writes carries the category of the logger it was given, so a subclass
    /// that hands up an <c>ILogger&lt;TSelf&gt;</c> makes the whole of its scheduling path filterable on
    /// its own name. The three paths are <c>Quartz.Xml.XmlSchedulingDataProcessor</c> for a scheduling
    /// file, <c>Quartz.Configuration.ContainerConfigurationProcessor</c> for what <c>AddQuartz</c>
    /// declared, and <c>Quartz.Plugins.Json.JsonSchedulingDataProcessor</c> for a JSON file — which used
    /// to be one category for all three, so "Adding 2 jobs, 2 triggers" said nothing about where they
    /// came from. The event ids are the same on every path.
    /// </remarks>
    /// <param name="logger">Where this processor writes, and the category it writes under.</param>
    /// <param name="typeLoader">Resolves the type names the declarations carry.</param>
    /// <param name="timeProvider">The clock the parsed schedules are measured against.</param>
    protected XmlSchedulingDataProcessor(
        ILogger logger,
        ITypeLoader typeLoader,
        TimeProvider timeProvider)
    {
        this.logger = logger;
        TypeLoader = typeLoader;
        this.timeProvider = timeProvider;

        OverwriteExistingData = true;
        IgnoreDuplicates = false;
    }

    /// <summary>
    /// Whether the existing scheduling data (with same identifiers) will be
    /// overwritten.
    /// </summary>
    /// <remarks>
    /// If false, and <see cref="IgnoreDuplicates" /> is not false, and jobs or
    /// triggers with the same names already exist as those in the file, an
    /// error will occur.
    /// </remarks>
    /// <seealso cref="IgnoreDuplicates" />
    public virtual bool OverwriteExistingData { get; set; }

    /// <summary>
    /// If true (and <see cref="OverwriteExistingData" /> is false) then any
    /// job/triggers encountered in this file that have names that already exist
    /// in the scheduler will be ignored, and no error will be produced.
    /// </summary>
    /// <seealso cref="OverwriteExistingData"/>
    public virtual bool IgnoreDuplicates { get; set; }

    /// <summary>
    /// If true (and <see cref="OverwriteExistingData" /> is true) then any
    /// job/triggers encountered in this file that already exist is scheduler
    /// will be updated with start time relative to old trigger. Effectively
    /// new trigger's last fire time will be updated to old trigger's last fire time
    /// and trigger's next fire time will updated to be next from this last fire time.
    /// </summary>
    public virtual bool ScheduleTriggerRelativeToReplacedTrigger { get; set; }

    /// <summary>
    /// What a start does with <paramref name="trigger" /> when its key is stored, as its declaration says:
    /// <see cref="ExistingTriggerHandling.Default" /> leaves it to <see cref="OverwriteExistingData" /> and
    /// <see cref="IgnoreDuplicates" />.
    /// </summary>
    /// <remarks>
    /// A scheduling file has no say of its own here, so the file processors answer
    /// <see cref="ExistingTriggerHandling.Default" /> for every trigger and their directives decide;
    /// <c>ContainerConfigurationProcessor</c> answers from the trigger's registration and the scheduler's
    /// <see cref="SchedulingOptions.ExistingTriggers" />.
    /// </remarks>
    /// <param name="trigger">A declared trigger.</param>
    protected virtual ExistingTriggerHandling ExistingTriggerHandlingOf(ITrigger trigger) => ExistingTriggerHandling.Default;

    /// <summary>
    /// What happens to a declared trigger whose key the store holds.
    /// </summary>
    private enum StoredTriggerAnswer
    {
        /// <summary>The declaration is stored over it, keeping what a re-applied trigger keeps.</summary>
        Replace,

        /// <summary>It is left as stored, because its declaration or the scheduler said <see cref="ExistingTriggerHandling.Keep" />.</summary>
        Keep,

        /// <summary>It is left as stored, because <see cref="IgnoreDuplicates" /> passes over every duplicate key.</summary>
        PassOver,

        /// <summary>The start fails: neither directive answers for a duplicate key.</summary>
        Refuse,
    }

    private StoredTriggerAnswer AnswerForStored(ITrigger trigger)
    {
        return ExistingTriggerHandlingOf(trigger) switch
        {
            ExistingTriggerHandling.Replace => StoredTriggerAnswer.Replace,
            ExistingTriggerHandling.Keep => StoredTriggerAnswer.Keep,
            _ when OverwriteExistingData => StoredTriggerAnswer.Replace,
            _ when IgnoreDuplicates => StoredTriggerAnswer.PassOver,
            _ => StoredTriggerAnswer.Refuse,
        };
    }

    /// <summary>
    /// Whether the start stores <paramref name="trigger" /> over <paramref name="stored" />, the trigger the store
    /// holds under its key; when it does not, says so in the log, or refuses the duplicate.
    /// </summary>
    /// <param name="trigger">The declared trigger.</param>
    /// <param name="stored">The stored trigger of the same key.</param>
    /// <param name="withItsJob">
    /// Whether the trigger is met beside its own job's declaration, which logs a trigger passed over as 5024
    /// rather than 5028, as each place always has.
    /// </param>
    /// <exception cref="ObjectAlreadyExistsException">Nothing answers for a duplicate key.</exception>
    private bool ReplacesStored(IMutableTrigger trigger, ITrigger stored, bool withItsJob)
    {
        StoredTriggerAnswer answer = AnswerForStored(trigger);
        if (answer == StoredTriggerAnswer.Replace)
        {
            if (logger.IsEnabled(LogLevel.Debug))
            {
                logger.ReschedulingJob(trigger.JobKey, trigger.Key);
            }

            return true;
        }

        if (answer == StoredTriggerAnswer.Refuse)
        {
            Throw.ObjectAlreadyExistsException(trigger);
        }

        // Kept as stored, the job it fires included, as a replace keeps it too (RescheduleJob keeps the job of
        // the trigger it replaces, and 5029 warns of it there). Said for Keep only, so IgnoreDuplicates logs
        // exactly what it always has.
        if (answer == StoredTriggerAnswer.Keep && !stored.JobKey.Equals(trigger.JobKey))
        {
            logger.KeptTriggerFiresAnotherJob(trigger.Key, trigger.JobKey, stored.JobKey);
        }

        if (withItsJob)
        {
            logger.NotOverwritingExistingTriggerByKey(stored.Key);
        }
        else
        {
            logger.NotOverwritingExistingTrigger(stored.Key);
        }

        return false;
    }

    protected virtual List<IJobDetail> LoadedJobs => new List<IJobDetail>(loadedJobs);

    protected virtual List<ITrigger> LoadedTriggers => new List<ITrigger>(loadedTriggers);

    protected ITypeLoader TypeLoader { get; }

    /// <summary>
    /// Process the xml file in the default location (a file named
    /// "quartz_jobs.xml" in the current working directory).
    /// </summary>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public virtual ValueTask ProcessFile(CancellationToken cancellationToken = default)
    {
        return ProcessFile(QuartzXmlFileName, cancellationToken);
    }

    /// <summary>
    /// Process the xml file named <see param="fileName" />.
    /// </summary>
    /// <param name="fileName">meta data file name.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public virtual ValueTask ProcessFile(
        string fileName,
        CancellationToken cancellationToken = default)
    {
        return ProcessFile(fileName, fileName, cancellationToken);
    }

    /// <summary>
    /// Process the xmlfile named <see param="fileName" /> with the given system
    /// ID.
    /// </summary>
    /// <param name="fileName">Name of the file.</param>
    /// <param name="systemId">The system id.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public virtual async ValueTask ProcessFile(
        string fileName,
        string systemId,
        CancellationToken cancellationToken = default)
    {
        // resolve file name first
        fileName = FileUtil.ResolveFile(fileName) ?? fileName;

        logger.ParsingFile(fileName, systemId);

        using (var stream = File.Open(fileName, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (StreamReader sr = new StreamReader(stream))
        {
            ProcessInternal(await sr.ReadToEndAsync(cancellationToken).ConfigureAwait(false));
        }
    }

    /// <summary>
    /// Process the xmlfile named <see param="fileName" /> with the given system
    /// ID.
    /// </summary>
    /// <param name="stream">The stream.</param>
    /// <param name="systemId">The system id.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public virtual async ValueTask ProcessStream(
        Stream stream,
        string? systemId,
        CancellationToken cancellationToken = default)
    {
        logger.ParsingStream(systemId);
        using StreamReader sr = new StreamReader(stream);
        ProcessInternal(await sr.ReadToEndAsync(cancellationToken).ConfigureAwait(false));
    }

    protected virtual void PrepareForProcessing()
    {
        ClearValidationExceptions();

        OverwriteExistingData = true;
        IgnoreDuplicates = false;
        ScheduleTriggerRelativeToReplacedTrigger = false;

        jobGroupsToDelete.Clear();
        jobsToDelete.Clear();
        triggerGroupsToDelete.Clear();
        triggersToDelete.Clear();

        loadedJobs.Clear();
        loadedTriggers.Clear();
        loadedJobKeys.Clear();
        loadedTriggerKeys.Clear();
    }

    protected virtual void ProcessInternal(string xml)
    {
        PrepareForProcessing();

        ValidateXml(xml);
        MaybeThrowValidationException();

        // read as object model
        JobSchedulingData data = JobSchedulingData.Read(xml);

        //
        // Extract pre-processing commands
        //
        foreach (PreProcessingCommands command in data.PreProcessingCommands)
        {
            foreach (string s in command.DeleteJobsInGroup)
            {
                var deleteJobGroup = s.NullSafeTrim();
                if (!string.IsNullOrEmpty(deleteJobGroup) && deleteJobGroup is not null)
                {
                    jobGroupsToDelete.Add(deleteJobGroup);
                }
            }

            foreach (string s in command.DeleteTriggersInGroup)
            {
                var deleteTriggerGroup = s.NullSafeTrim();
                if (!string.IsNullOrEmpty(deleteTriggerGroup) && deleteTriggerGroup is not null)
                {
                    triggerGroupsToDelete.Add(deleteTriggerGroup);
                }
            }

            foreach (KeyReference s in command.DeleteJobs)
            {
                var name = s.Name.TrimEmptyToNull();
                var group = s.Group.TrimEmptyToNull();

                if (name is null)
                {
                    Throw.SchedulerConfigException("Encountered a 'delete-job' command without a name specified.");
                }

                jobsToDelete.Add(new JobKey(name, group ?? Key<string>.DefaultGroup));
            }

            foreach (KeyReference s in command.DeleteTriggers)
            {
                var name = s.Name.TrimEmptyToNull();
                var group = s.Group.TrimEmptyToNull() ?? Key<string>.DefaultGroup;

                if (name is null)
                {
                    Throw.SchedulerConfigException("Encountered a 'delete-trigger' command without a name specified.");
                }

                triggersToDelete.Add(new TriggerKey(name, group));
            }
        }

        if (logger.IsEnabled(LogLevel.Debug))
        {
            logger.FoundDeleteJobGroupCommands(jobGroupsToDelete.Count);
            logger.FoundDeleteTriggerGroupCommands(triggerGroupsToDelete.Count);
            logger.FoundDeleteJobCommands(jobsToDelete.Count);
            logger.FoundDeleteTriggerCommands(triggersToDelete.Count);
        }

        //
        // Extract directives
        //
        if (data.Directives is not null)
        {
            logger.OverwriteExistingDataSpecified(data.Directives.OverwriteExistingData);
            OverwriteExistingData = data.Directives.OverwriteExistingData;

            logger.IgnoreDuplicatesSpecified(data.Directives.IgnoreDuplicates);
            IgnoreDuplicates = data.Directives.IgnoreDuplicates;

            logger.ScheduleTriggerRelativeSpecified(data.Directives.ScheduleTriggerRelativeToReplacedTrigger);
            ScheduleTriggerRelativeToReplacedTrigger = data.Directives.ScheduleTriggerRelativeToReplacedTrigger;
        }
        else
        {
            logger.OverwriteExistingDataDefaulted(OverwriteExistingData);
            logger.IgnoreDuplicatesDefaulted(IgnoreDuplicates);
            logger.ScheduleTriggerRelativeDefaulted(ScheduleTriggerRelativeToReplacedTrigger);
        }

        //
        // Extract Job definitions...
        //
        logger.FoundJobDefinitions(data.Jobs.Count);

        foreach (JobDefinition jobDefinition in data.Jobs)
        {
            var jobName = jobDefinition.Name.TrimEmptyToNull();
            var jobGroup = jobDefinition.Group.TrimEmptyToNull() ?? Key<string>.DefaultGroup;
            var jobDescription = jobDefinition.Description.TrimEmptyToNull();
            var jobTypeName = jobDefinition.JobType.TrimEmptyToNull();

            // Through the scheduler's loader, which answers from the registered types and from the
            // runtime only where the type-name switch allows; JobType.Resolve hands the type on with the
            // annotation OfType asks for.
            Type jobType = JobType.Resolve(jobTypeName!, TypeLoader)!;

            IJobDetail jobDetail = JobBuilder.Create().OfType(jobType)
                .WithIdentity(jobName!, jobGroup)
                .WithDescription(jobDescription)
                .StoreDurably(jobDefinition.Durable)
                .RequestRecovery(jobDefinition.RequestsRecovery)
                .Build();

            foreach (JobDataMapEntry entry in jobDefinition.JobDataMap)
            {
                var key = entry.Key!.Trim();
                var value = entry.Value.TrimEmptyToNull();
                jobDetail.JobDataMap.Add(key, value!);
            }

            if (logger.IsEnabled(LogLevel.Debug))
            {
                logger.ParsedJobDefinition(jobDetail);
            }

            AddJobToSchedule(jobDetail);
        }

        //
        // Extract Trigger definitions...
        //
        logger.FoundTriggerDefinitions(data.Triggers.Count);

        foreach (TriggerDefinition triggerNode in data.Triggers)
        {
            var triggerName = triggerNode.Name.TrimEmptyToNull()!;
            var triggerGroup = triggerNode.Group.TrimEmptyToNull() ?? Key<string>.DefaultGroup;
            var triggerDescription = triggerNode.Description.TrimEmptyToNull();
            var triggerCalendarRef = triggerNode.CalendarName.TrimEmptyToNull();
            string? triggerExecutionGroup = triggerNode.ExecutionGroup.TrimEmptyToNull();
            RetryPolicy? triggerRetryPolicy = SchedulingFileValues.ReadRetryPolicy(triggerNode.RetryPolicy.TrimEmptyToNull(), $"XML trigger '{triggerName}'");
            PreferredNode triggerPreferredNode = SchedulingFileValues.ReadPreferredNode(triggerNode.PreferredNode.TrimEmptyToNull(), $"XML trigger '{triggerName}'");
            Continuation triggerContinuation = SchedulingFileValues.ReadContinuation(
                triggerNode.ContinuesAfterName.TrimEmptyToNull(),
                triggerNode.ContinuesAfterGroup.TrimEmptyToNull(),
                triggerNode.ContinuationCondition.TrimEmptyToNull(),
                $"XML trigger '{triggerName}'");
            OverlapPolicy triggerOverlapPolicy = SchedulingFileValues.ReadOverlapPolicy(triggerNode.OverlapPolicy.TrimEmptyToNull(), $"XML trigger '{triggerName}'");
            TimeSpan? triggerMisfireThreshold = SchedulingFileValues.ReadMisfireThreshold(triggerNode.MisfireThreshold.TrimEmptyToNull(), $"XML trigger '{triggerName}'");
            TimeSpan? triggerJobTimeout = SchedulingFileValues.ReadJobTimeout(triggerNode.JobTimeout.TrimEmptyToNull(), $"XML trigger '{triggerName}'");
            string triggerJobName = triggerNode.JobName.TrimEmptyToNull()!;
            string triggerJobGroup = triggerNode.JobGroup.TrimEmptyToNull() ?? Key<string>.DefaultGroup;

            int triggerPriority = TriggerConstants.DefaultPriority;
            if (!string.IsNullOrWhiteSpace(triggerNode.Priority))
            {
                triggerPriority = Convert.ToInt32(triggerNode.Priority, CultureInfo.InvariantCulture);
            }

            DateTimeOffset triggerStartTime = timeProvider.GetUtcNow();
            if (triggerNode.StartTime is DateTime time)
            {
                triggerStartTime = new DateTimeOffset(time);
            }
            else if (triggerNode.StartTimeSecondsInFuture is not null)
            {
                triggerStartTime = triggerStartTime.AddSeconds(Convert.ToInt32(triggerNode.StartTimeSecondsInFuture, CultureInfo.InvariantCulture));
            }

            DateTimeOffset? triggerEndTime = triggerNode.EndTime is DateTime endTime ? new DateTimeOffset(endTime) : null;

            IScheduleBuilder scheduleBuilder;

            if (triggerNode is SimpleTriggerDefinition simpleTrigger)
            {
                var repeatCountString = simpleTrigger.RepeatCount.TrimEmptyToNull();
                var repeatIntervalString = simpleTrigger.RepeatInterval.TrimEmptyToNull();

                int repeatCount = ParseSimpleTriggerRepeatCount(repeatCountString!);
                TimeSpan repeatInterval = repeatIntervalString is null ? TimeSpan.Zero : TimeSpan.FromMilliseconds(Convert.ToInt64(repeatIntervalString, CultureInfo.InvariantCulture));

                scheduleBuilder = SimpleScheduleBuilder.Create()
                    .WithInterval(repeatInterval)
                    .WithRepeatCount(repeatCount)
                    .MeasureIntervalFromCompletion(simpleTrigger.MeasureIntervalFromCompletion);

                if (!string.IsNullOrWhiteSpace(simpleTrigger.MisfireInstruction))
                {
                    ((SimpleScheduleBuilder) scheduleBuilder).WithMisfireInstruction((SimpleTriggerMisfireInstruction) ReadMisfireInstructionFromString(TriggerFamily.Simple, simpleTrigger.MisfireInstruction));
                }
            }
            else if (triggerNode is CronTriggerDefinition cronTrigger)
            {
                var cronExpression = cronTrigger.CronExpression.TrimEmptyToNull();
                var timezoneString = cronTrigger.TimeZone.TrimEmptyToNull();

                TimeZoneInfo? tz = timezoneString is not null ? TimeZones.FindById(timezoneString) : null;
                scheduleBuilder = CronScheduleBuilder.Create(cronExpression!)
                    .InTimeZone(tz);

                if (!string.IsNullOrWhiteSpace(cronTrigger.MisfireInstruction))
                {
                    ((CronScheduleBuilder) scheduleBuilder).WithMisfireInstruction((CronTriggerMisfireInstruction) ReadMisfireInstructionFromString(TriggerFamily.Cron, cronTrigger.MisfireInstruction));
                }
            }
            else if (triggerNode is CalendarIntervalTriggerDefinition calendarIntervalTrigger)
            {
                var repeatIntervalString = calendarIntervalTrigger.RepeatInterval.TrimEmptyToNull();

                IntervalUnit intervalUnit = ParseDateIntervalTriggerIntervalUnit(calendarIntervalTrigger.RepeatIntervalUnit.TrimEmptyToNull());
                int repeatInterval = repeatIntervalString is null ? 0 : Convert.ToInt32(repeatIntervalString, CultureInfo.InvariantCulture);

                scheduleBuilder = CalendarIntervalScheduleBuilder.Create()
                    .WithInterval(repeatInterval, intervalUnit);

                if (!string.IsNullOrWhiteSpace(calendarIntervalTrigger.MisfireInstruction))
                {
                    ((CalendarIntervalScheduleBuilder) scheduleBuilder).WithMisfireInstruction((CalendarIntervalTriggerMisfireInstruction) ReadMisfireInstructionFromString(TriggerFamily.CalendarInterval, calendarIntervalTrigger.MisfireInstruction));
                }
            }
            else
            {
                Throw.SchedulerConfigException("Unknown trigger type in XML configuration");
                return;
            }

            TriggerBuilder<IJob> triggerBuilder = TriggerBuilder.Create(timeProvider)
                .WithIdentity(triggerName, triggerGroup)
                .WithDescription(triggerDescription)
                .ForJob(triggerJobName, triggerJobGroup)
                .StartAt(triggerStartTime)
                .EndAt(triggerEndTime)
                .WithPriority(triggerPriority)
                .WithCalendarName(triggerCalendarRef)
                // Literal: a file names the group it means, not a template.
                .WithExecutionGroup(triggerExecutionGroup is null ? null : ExecutionGroupTemplate.Escape(triggerExecutionGroup))
                .WithRetryPolicy(triggerRetryPolicy)
                .WithPreferredNode(triggerPreferredNode)
                .WithOverlapPolicy(triggerOverlapPolicy)
                .WithSchedule(scheduleBuilder);

            // StartAfter composes with the schedule rather than replacing it, and refuses a parent that
            // is not there to name - so it is called only when the document declared one.
            if (triggerContinuation.Parent is { } continuationParent)
            {
                triggerBuilder.StartAfter(continuationParent, triggerContinuation.When);
            }

            // Only when the document states one: the builder takes a positive threshold, and one it is
            // never given builds a trigger on the store's.
            if (triggerMisfireThreshold is { } misfireThreshold)
            {
                triggerBuilder.WithMisfireThreshold(misfireThreshold);
            }

            triggerBuilder.WithJobTimeout(triggerJobTimeout);

            IMutableTrigger trigger = (IMutableTrigger) triggerBuilder.Build();

            foreach (JobDataMapEntry entry in triggerNode.JobDataMap)
            {
                string key = entry.Key.TrimEmptyToNull()!;
                var value = entry.Value.TrimEmptyToNull();
                trigger.JobDataMap.Add(key, value!);
            }

            if (logger.IsEnabled(LogLevel.Debug))
            {
                logger.ParsedTriggerDefinition(trigger);
            }

            AddTriggerToSchedule(trigger);
        }
    }

    /// <summary>
    /// Accepts a parsed job definition into the set that will be scheduled.
    /// </summary>
    /// <remarks>
    /// Every loader funnels its jobs through here, so this is where a job key declared twice in one
    /// document is caught; an override that does not call <c>base</c> gives that check up.
    /// </remarks>
    /// <exception cref="SchedulingDataValidationException">
    /// The document being processed has already declared a job with this name and group.
    /// </exception>
    protected virtual void AddJobToSchedule(IJobDetail job)
    {
        if (!loadedJobKeys.Add(job.Key))
        {
            throw new SchedulingDataValidationException(
                $"Job '{job.Key}' is defined more than once in the scheduling data. {DirectivesDoNotApply}");
        }

        loadedJobs.Add(job);
    }

    /// <summary>
    /// Accepts a parsed trigger definition into the set that will be scheduled.
    /// </summary>
    /// <remarks>
    /// Every loader funnels its triggers through here, so this is where a trigger key declared twice
    /// in one document is caught; an override that does not call <c>base</c> gives that check up.
    /// </remarks>
    /// <exception cref="SchedulingDataValidationException">
    /// The document being processed has already declared a trigger with this name and group.
    /// </exception>
    protected virtual void AddTriggerToSchedule(IMutableTrigger trigger)
    {
        if (!loadedTriggerKeys.Add(trigger.Key))
        {
            throw new SchedulingDataValidationException(
                $"Trigger '{trigger.Key}' is defined more than once in the scheduling data. {DirectivesDoNotApply}");
        }

        loadedTriggers.Add(trigger);
    }

    protected virtual int ParseSimpleTriggerRepeatCount(string repeatCount)
    {
        int value = Convert.ToInt32(repeatCount, CultureInfo.InvariantCulture);
        return value;
    }

    /// <summary>
    /// Resolves a <c>misfire-instruction</c> element's text as the given trigger family spells it.
    /// </summary>
    /// <remarks>
    /// A name belonging to another family is accepted with a warning when its code is valid here,
    /// which is what the previous reflection-based lookup did silently. This used to be a
    /// <c>protected virtual</c> seam that took no family, and so could not tell the families apart.
    /// </remarks>
    private int ReadMisfireInstructionFromString(TriggerFamily family, string misfireInstruction)
    {
        return MisfireInstructionNames.Resolve(family, misfireInstruction, logger);
    }

    protected virtual IntervalUnit ParseDateIntervalTriggerIntervalUnit(string? intervalUnit)
    {
        if (string.IsNullOrEmpty(intervalUnit) || intervalUnit is null)
        {
            return IntervalUnit.Day;
        }

        if (!TryParseEnum(intervalUnit, out IntervalUnit retValue))
        {
            Throw.SchedulerConfigException("Unknown interval unit for DateIntervalTrigger: " + intervalUnit);
        }

        return retValue;
    }

    /// <remarks>
    /// The generic overloads of <see cref="Enum.GetNames{TEnum}" /> and <see cref="Enum.GetValues{TEnum}" />
    /// rather than the ones taking a <see cref="Type" />: building an array of an enum type named at runtime
    /// is code the AOT compiler would have to generate, and the constraint means it never has to.
    /// </remarks>
    protected virtual bool TryParseEnum<T>(string value, out T result) where T : struct, Enum
    {
        string[] names = Enum.GetNames<T>();
        result = Enum.GetValues<T>()[0];
        foreach (string name in names)
        {
            if (name == value)
            {
                result = Enum.Parse<T>(name);
                return true;
            }
        }

        return false;
    }

    private void ValidateXml(string xml)
    {
        try
        {
            var settings = new XmlReaderSettings
            {
                ValidationType = ValidationType.Schema,
                ValidationFlags = XmlSchemaValidationFlags.ProcessInlineSchema
                                  | XmlSchemaValidationFlags.ProcessSchemaLocation
                                  | XmlSchemaValidationFlags.ReportValidationWarnings
            };

            using var stream = typeof(XmlSchedulingDataProcessor).Assembly.GetManifestResourceStream(QuartzXsdResourceName);

            if (stream is null)
            {
                Throw.ArgumentException("Could not read XSD from embedded resource");
            }

            var schema = XmlSchema.Read(XmlReader.Create(stream), XmlValidationCallBack);
            settings.Schemas.Add(schema!);
            settings.ValidationEventHandler += XmlValidationCallBack;

            // stream to validate
            using var reader = XmlReader.Create(new StringReader(xml), settings);
            while (reader.Read())
            {
            }
        }
        catch (Exception ex)
        {
            logger.SchemaValidationUnavailable(ex.Message, ex);
        }
    }

    private void XmlValidationCallBack(object? sender, ValidationEventArgs e)
    {
        if (e.Severity == XmlSeverityType.Error)
        {
            validationExceptions.Add(e.Exception);
        }
        else
        {
            logger.SchemaValidationWarning(e.Message);
        }
    }

    /// <summary>
    /// Process the xml file in the default location, and schedule all of the jobs defined within it.
    /// </summary>
    /// <remarks>Note that we will set overwriteExistingJobs after the default xml is parsed.</remarks>
    public async ValueTask ProcessFileAndScheduleJobs(
        IScheduler scheduler,
        bool overwriteExistingJobs,
        CancellationToken cancellationToken = default)
    {
        await ProcessFile(QuartzXmlFileName, QuartzXmlFileName, cancellationToken).ConfigureAwait(false);
        // The overwriteExistingJobs flag was set by ProcessFile() -> PrepareForProcessing(), then by xml parsing, and then now
        // we need to reset it again here by this method parameter to override it.
        OverwriteExistingData = overwriteExistingJobs;
        await ExecutePreProcessCommands(scheduler, cancellationToken).ConfigureAwait(false);
        await ScheduleJobs(scheduler, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Process the xml file in the default location, and schedule all of the
    /// jobs defined within it.
    /// </summary>
    public virtual ValueTask ProcessFileAndScheduleJobs(
        IScheduler scheduler,
        CancellationToken cancellationToken = default)
    {
        return ProcessFileAndScheduleJobs(QuartzXmlFileName, scheduler, cancellationToken);
    }

    /// <summary>
    /// Process the xml file in the given location, and schedule all of the
    /// jobs defined within it.
    /// </summary>
    /// <param name="fileName">meta data file name.</param>
    /// <param name="scheduler">The scheduler.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public virtual ValueTask ProcessFileAndScheduleJobs(
        string fileName,
        IScheduler scheduler,
        CancellationToken cancellationToken = default)
    {
        return ProcessFileAndScheduleJobs(fileName, fileName, scheduler, cancellationToken);
    }

    /// <summary>
    /// Process the xml file in the given location, and schedule all of the
    /// jobs defined within it.
    /// </summary>
    /// <param name="fileName">Name of the file.</param>
    /// <param name="systemId">The system id.</param>
    /// <param name="scheduler">The scheduler.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public virtual async ValueTask ProcessFileAndScheduleJobs(
        string fileName,
        string systemId,
        IScheduler scheduler,
        CancellationToken cancellationToken = default)
    {
        await ProcessFile(fileName, systemId, cancellationToken).ConfigureAwait(false);
        await ExecutePreProcessCommands(scheduler, cancellationToken).ConfigureAwait(false);
        await ScheduleJobs(scheduler, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Process the xml file in the given location, and schedule all of the
    /// jobs defined within it.
    /// </summary>
    /// <param name="stream">stream to read XML data from.</param>
    /// <param name="scheduler">The scheduler.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public virtual async ValueTask ProcessStreamAndScheduleJobs(
        Stream stream,
        IScheduler scheduler,
        CancellationToken cancellationToken = default)
    {
        using (var sr = new StreamReader(stream))
        {
            ProcessInternal(await sr.ReadToEndAsync(cancellationToken).ConfigureAwait(false));
        }

        await ExecutePreProcessCommands(scheduler, cancellationToken).ConfigureAwait(false);
        await ScheduleJobs(scheduler, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Schedules the given sets of jobs and triggers.
    /// </summary>
    /// <param name="scheduler">The scheduler.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public virtual async ValueTask ScheduleJobs(
        IScheduler scheduler,
        CancellationToken cancellationToken = default)
    {
        List<IJobDetail> jobs = new List<IJobDetail>(LoadedJobs);
        List<ITrigger> triggers = new List<ITrigger>(LoadedTriggers);

        // Before anything is stored, so a key passed over below is still recorded as declared: the
        // first start prunes the owned groups against these, when the scheduler keeps a record. A
        // declared trigger names its job, so that job is declared too, wherever it was stored from.
        // A trigger the start stores over the stored one does so at every start, which is what the
        // dashboard warns an editor of (#4412); one it keeps, or passes over, leaves an edit in place.
        if (Configuration.DeclaredContent.Of(scheduler) is { } record)
        {
            record.Declare(
                jobs.Select(static x => x.Key).Concat(triggers.Select(static x => x.JobKey)),
                triggers.Where(x => AnswerForStored(x) == StoredTriggerAnswer.Replace).Select(static x => x.Key),
                storesOverStored: true);
            record.Declare(
                [],
                triggers.Where(x => AnswerForStored(x) != StoredTriggerAnswer.Replace).Select(static x => x.Key),
                storesOverStored: false);
            record.NeverPrune(jobGroupsToNeverDelete, triggerGroupsToNeverDelete);
        }

        logger.AddingJobsAndTriggers(jobs.Count, triggers.Count);

        Dictionary<JobKey, List<IMutableTrigger>> triggersByFQJobName = BuildTriggersByFullyQualifiedJobNameMap(triggers);

        // The keys of the triggers the per-job loop below deals with. Those lists are built from
        // `triggers` but are not backed by it, so taking a trigger out of its job's list leaves it in
        // `triggers` for the trailing loop to meet a second time — which is how a trigger loaded beside
        // its own job used to be scheduled and then immediately rescheduled, the reschedule restoring
        // the fire times the first scheduling had already computed (#3554).
        HashSet<TriggerKey> handledTriggerKeys = [];

        // A store refuses a continuation of a trigger it does not hold, so a continuation whose parent
        // this document also declares is stored after that parent, wherever the two sit in it: the
        // parent is named rather than resolved as the document is read, and declaring it later is not
        // an ordering a file has to know about. `declared` is every trigger key the document names,
        // `present` the ones the store already holds, and `deferred` what waits for one of them.
        HashSet<TriggerKey> declared = [];
        foreach (ITrigger trigger in triggers)
        {
            declared.Add(trigger.Key);
        }

        HashSet<TriggerKey> present = [];
        List<DeferredContinuation> deferred = [];

        // add each job, and it's associated triggers
        while (jobs.Count > 0)
        {
            // remove jobs as we handle them...
            IJobDetail detail = jobs[0];
            jobs.Remove(detail);

            IJobDetail? dupeJ = null;
            try
            {
                // The existing job could have been deleted, and Quartz API doesn't allow us to query this without
                // loading the job class, so use try/catch to handle it.
                dupeJ = await scheduler.GetJobDetail(detail.Key, cancellationToken).ConfigureAwait(false);
            }
            catch (JobPersistenceException e)
            {
                if (e.InnerException is TypeLoadException && OverwriteExistingData)
                {
                    // We are going to replace jobDetail anyway, so just delete it first.
                    logger.RemovingJob(detail.Key);
                    await scheduler.DeleteJob(detail.Key, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    throw;
                }
            }

            if (dupeJ is not null)
            {
                if (!OverwriteExistingData && IgnoreDuplicates)
                {
                    logger.NotOverwritingExistingJob(dupeJ.Key);
                    continue; // just ignore the entry
                }

                if (!OverwriteExistingData && !IgnoreDuplicates)
                {
                    Throw.ObjectAlreadyExistsException(detail);
                }
            }

            if (dupeJ is not null)
            {
                logger.ReplacingJob(detail.Key);
            }
            else
            {
                logger.AddingJob(detail.Key);
            }

            triggersByFQJobName.TryGetValue(detail.Key, out var triggersOfJob);

            if (!detail.Durable && (triggersOfJob is null || triggersOfJob.Count == 0))
            {
                if (dupeJ is null)
                {
                    Throw.SchedulerException(
                        $"A new job defined without any triggers must be durable: {detail.Key}. Mark it durable "
                        + "(StoreDurably() in code, durable in a schedule file), or give it a trigger.");
                }

                if (dupeJ.Durable && await JobHasNoTriggers(scheduler, detail.Key, cancellationToken).ConfigureAwait(false))
                {
                    Throw.SchedulerException(
                        "Can't change existing durable job without triggers to non-durable: " +
                        detail.Key);
                }
            }

            if (dupeJ is not null || detail.Durable)
            {
                if (triggersOfJob is not null && triggersOfJob.Count > 0)
                {
                    // add the job regardless is durable or not b/c we have trigger to add
                    await scheduler.AddJob(detail, new AddJobOptions { Replace = true, StoreNonDurableWhileAwaitingScheduling = true }, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    // add the job only if a replacement or durable, else exception will throw!
                    await scheduler.AddJob(detail, new AddJobOptions { Replace = true }, cancellationToken).ConfigureAwait(false);
                }
            }
            else
            {
                bool addJobWithFirstSchedule = true;

                // Add triggers related to the job...
                while (triggersOfJob!.Count > 0)
                {
                    IMutableTrigger trigger = triggersOfJob[0];
                    // remove triggers as we handle them...
                    triggersOfJob.Remove(trigger);
                    handledTriggerKeys.Add(trigger.Key);

                    ITrigger? dupeT = await scheduler.GetTrigger(trigger.Key, cancellationToken).ConfigureAwait(false);
                    if (dupeT is not null)
                    {
                        // In the store already, so a parent of a continuation from here on either way.
                        present.Add(trigger.Key);

                        if (!ReplacesStored(trigger, dupeT, withItsJob: true))
                        {
                            continue; // just ignore the trigger (and possibly job)
                        }

                        if (!dupeT.JobKey.Equals(trigger.JobKey))
                        {
                            ReportDuplicateTrigger(trigger);
                        }

                        if (WaitsForALaterTrigger(trigger, declared, present))
                        {
                            deferred.Add(new DeferredContinuation(trigger, NewJob: null, Existing: dupeT));
                            continue;
                        }

                        await DoRescheduleJob(scheduler, trigger, dupeT, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        // The job goes with the first trigger that is stored rather than the first one
                        // met, so it is still to be stored when a held-back continuation is the first.
                        if (WaitsForALaterTrigger(trigger, declared, present))
                        {
                            deferred.Add(new DeferredContinuation(trigger, NewJob: detail, Existing: null));
                            continue;
                        }

                        if (logger.IsEnabled(LogLevel.Debug))
                        {
                            logger.SchedulingJob(trigger.JobKey, trigger.Key);
                        }

                        try
                        {
                            if (addJobWithFirstSchedule)
                            {
                                await scheduler.ScheduleJob(detail, trigger, cancellationToken: cancellationToken).ConfigureAwait(false); // add the job if it's not in yet...
                                addJobWithFirstSchedule = false;
                            }
                            else
                            {
                                await scheduler.ScheduleJob(trigger, cancellationToken: cancellationToken).ConfigureAwait(false);
                            }
                        }
                        catch (ObjectAlreadyExistsException)
                        {
                            // Another node stored it between the read and this call, from the same declarations,
                            // so it is replaced whatever ExistingTriggerHandling says: there is no edit of an
                            // operator's in a trigger that was not there a moment ago.
                            if (logger.IsEnabled(LogLevel.Debug))
                            {
                                logger.TriggerAlreadyExistedWillReschedule(trigger.Key, detail.Key);
                            }

                            // Let's try one more time as reschedule.
                            var oldTrigger = await scheduler.GetTrigger(trigger.Key, cancellationToken).ConfigureAwait(false);
                            await DoRescheduleJob(scheduler, trigger, oldTrigger, cancellationToken).ConfigureAwait(false);
                        }

                        present.Add(trigger.Key);
                    }
                }
            }
        }

        // add triggers that weren't associated with a new job... (those we already handled are skipped)
        foreach (IMutableTrigger trigger in triggers)
        {
            if (handledTriggerKeys.Contains(trigger.Key))
            {
                continue;
            }

            ITrigger? dupeT = await scheduler.GetTrigger(trigger.Key, cancellationToken).ConfigureAwait(false);
            if (dupeT is not null)
            {
                present.Add(trigger.Key);

                if (!ReplacesStored(trigger, dupeT, withItsJob: false))
                {
                    continue; // just ignore the trigger
                }

                if (!dupeT.JobKey.Equals(trigger.JobKey))
                {
                    ReportDuplicateTrigger(trigger);
                }

                if (WaitsForALaterTrigger(trigger, declared, present))
                {
                    deferred.Add(new DeferredContinuation(trigger, NewJob: null, Existing: dupeT));
                    continue;
                }

                await DoRescheduleJob(scheduler, trigger, dupeT, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                if (WaitsForALaterTrigger(trigger, declared, present))
                {
                    deferred.Add(new DeferredContinuation(trigger, NewJob: null, Existing: null));
                    continue;
                }

                if (logger.IsEnabled(LogLevel.Debug))
                {
                    logger.SchedulingJob(trigger.JobKey, trigger.Key);
                }

                try
                {
                    await scheduler.ScheduleJob(trigger, cancellationToken: cancellationToken).ConfigureAwait(false);
                }
                catch (ObjectAlreadyExistsException)
                {
                    if (logger.IsEnabled(LogLevel.Debug))
                    {
                        logger.TriggerAlreadyExistedWillReschedule(trigger.Key, trigger.JobKey);
                    }

                    // Let's rescheduleJob one more time.
                    var oldTrigger = await scheduler.GetTrigger(trigger.Key, cancellationToken).ConfigureAwait(false);
                    await DoRescheduleJob(scheduler, trigger, oldTrigger, cancellationToken).ConfigureAwait(false);
                }

                present.Add(trigger.Key);
            }
        }

        await ScheduleDeferredContinuations(scheduler, deferred, declared, present, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// A continuation held back because the parent it waits for is declared later in the document, and
    /// what it takes to store it once that parent is in the store.
    /// </summary>
    /// <param name="Trigger">The continuation.</param>
    /// <param name="NewJob">
    /// Its job, when the document defines the job and the job may not be stored yet — every trigger of it
    /// met so far having been held back too.
    /// </param>
    /// <param name="Existing">The trigger of the same key already in the store, when this is a reschedule.</param>
    private sealed record DeferredContinuation(IMutableTrigger Trigger, IJobDetail? NewJob, ITrigger? Existing);

    /// <summary>
    /// Whether <paramref name="trigger" /> waits for a trigger this document declares and has not yet
    /// put in the store — which a store would refuse it for.
    /// </summary>
    private static bool WaitsForALaterTrigger(ITrigger trigger, HashSet<TriggerKey> declared, HashSet<TriggerKey> present)
    {
        return trigger.Continuation.Parent is { } parent
               && !parent.Equals(trigger.Key)
               && declared.Contains(parent)
               && !present.Contains(parent);
    }

    /// <summary>
    /// Stores the held-back continuations, each once the parent it waits for is in the store.
    /// </summary>
    /// <remarks>
    /// A chain is stored parent first however deep it goes, because each pass stores whatever has its
    /// parent in place by then. What is left when nothing can go waits in a loop — each for another that
    /// is waiting too — and the first of it is stored anyway: the store's refusal, naming the parent that
    /// does not exist or, when the loop's triggers are stored already and only rescheduled, the loop
    /// (#4416), is the error such a document has earned.
    /// </remarks>
    private async ValueTask ScheduleDeferredContinuations(
        IScheduler scheduler,
        List<DeferredContinuation> deferred,
        HashSet<TriggerKey> declared,
        HashSet<TriggerKey> present,
        CancellationToken cancellationToken)
    {
        while (deferred.Count > 0)
        {
            int ready = deferred.FindIndex(x => !WaitsForALaterTrigger(x.Trigger, declared, present));
            int index = ready < 0 ? 0 : ready;

            DeferredContinuation next = deferred[index];
            deferred.RemoveAt(index);

            if (next.Existing is not null)
            {
                await DoRescheduleJob(scheduler, next.Trigger, next.Existing, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                if (logger.IsEnabled(LogLevel.Debug))
                {
                    logger.SchedulingJob(next.Trigger.JobKey, next.Trigger.Key);
                }

                if (next.NewJob is not null && !await scheduler.Exists(next.NewJob.Key, cancellationToken).ConfigureAwait(false))
                {
                    await scheduler.ScheduleJob(next.NewJob, next.Trigger, cancellationToken: cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await scheduler.ScheduleJob(next.Trigger, cancellationToken: cancellationToken).ConfigureAwait(false);
                }
            }

            present.Add(next.Trigger.Key);
        }
    }

    private void ReportDuplicateTrigger(IMutableTrigger trigger)
    {
        logger.DuplicatelyNamedTrigger(trigger.Key);
    }

    /// <summary>
    /// How many times a declared trigger is worked out again from a stored trigger that fired between the
    /// read and the replace before the start leaves it as stored. A trigger that fires this often in a window
    /// of milliseconds is a configuration to report, not to wait out.
    /// </summary>
    private const int MaxReapplyAttempts = 8;

    /// <summary>
    /// Replaces a stored trigger with a declared one, the declared one given the stored one's schedule and
    /// run state where it keeps them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The stored trigger was read outside the store's lock, and another node may fire it before the
    /// replace. The replace is held to the run state that was read: a store that finds the trigger fired
    /// since leaves it alone and answers that it replaced nothing, and the trigger is read again and the
    /// declared one worked out once more from a fresh copy (#4324). Without that, the replace put back the
    /// fire time the other node had just fired, and it ran twice. A store that leaves the instruction
    /// unread replaces as it always has.
    /// </para>
    /// <para>
    /// A trigger the store no longer holds when it is asked is not stored here, as before. One that fires
    /// between every read and its replace, <see cref="MaxReapplyAttempts" /> times over, is left as stored
    /// with a warning, and the start goes on: the store refused each write, so nothing is lost but this
    /// start's change to it, which the next start applies.
    /// </para>
    /// </remarks>
    private async ValueTask<DateTimeOffset?> DoRescheduleJob(
        IScheduler scheduler,
        IMutableTrigger trigger,
        ITrigger? oldTrigger,
        CancellationToken cancellationToken = default)
    {
        if (trigger is not TriggerBase || oldTrigger is null)
        {
            return await RescheduleOnce(scheduler, trigger, oldTrigger, cancellationToken).ConfigureAwait(false);
        }

        // Each attempt works on a copy of the declaration as it came in: working it out and rescheduling it
        // both write to the trigger they are given.
        ITrigger declared = trigger.Clone();
        for (int attempt = 1; ; attempt++)
        {
            DateTimeOffset? firstFireTime = await RescheduleOnce(scheduler, trigger, oldTrigger, cancellationToken).ConfigureAwait(false);
            if (firstFireTime is not null)
            {
                return firstFireTime;
            }

            ITrigger? current = await scheduler.GetTrigger(trigger.Key, cancellationToken).ConfigureAwait(false);
            if (current is null)
            {
                return null;
            }

            if (attempt >= MaxReapplyAttempts)
            {
                // The store refused every write, so the trigger is as it stood and nothing ran twice. The
                // start goes on with the declarations after this one, and the next start applies this one.
                logger.DeclaredTriggerLeftAsStored(trigger.Key, attempt);
                return null;
            }

            logger.DeclaredTriggerReappliedAgain(trigger.Key);
            oldTrigger = current;
            trigger = (IMutableTrigger) declared.Clone();
        }
    }

    private async ValueTask<DateTimeOffset?> RescheduleOnce(
        IScheduler scheduler,
        IMutableTrigger trigger,
        ITrigger? oldTrigger,
        CancellationToken cancellationToken)
    {
        if (oldTrigger is not null)
        {
            ScheduleRelativeToReplacedTrigger(trigger, oldTrigger);
            KeepRunState(trigger, oldTrigger);
        }

        // A redeploy must not resume a trigger an operator paused (#4128), nor put back a fire time another
        // node fired since the read (#4324). The store decides both under its own lock, from the trigger it
        // replaces: the pause through the option any application can ask for (#4581), the read through an
        // instruction on the trigger that only this processor gives.
        if (trigger is not TriggerBase reapplied || oldTrigger is null)
        {
            return await scheduler.RescheduleJobWith(trigger.Key, trigger, RescheduleJobOptions.KeepingPause, cancellationToken).ConfigureAwait(false);
        }

        reapplied.ReplacesRunStateAsRead = TriggerRunStateAsRead.Of(oldTrigger);
        try
        {
            return await scheduler.RescheduleJobWith(trigger.Key, trigger, RescheduleJobOptions.KeepingPause, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            reapplied.ReplacesRunStateAsRead = null;
        }
    }

    private void ScheduleRelativeToReplacedTrigger(IMutableTrigger trigger, ITrigger oldTrigger)
    {
        // if this is a trigger with default start time we can consider relative scheduling
        if (trigger.StartTimeUtc - timeProvider.GetUtcNow() < TimeSpan.FromSeconds(5) && ScheduleTriggerRelativeToReplacedTrigger)
        {
            logger.UsingRelativeScheduling(trigger.Key);

            var oldTriggerPreviousFireTime = oldTrigger.PreviousFireTimeUtc;
            trigger.StartTimeUtc = oldTrigger.StartTimeUtc;
            ((IOperableTrigger) trigger).PreviousFireTimeUtc = oldTriggerPreviousFireTime;
            // if oldTriggerPreviousFireTime is null then NextFireTime should be set relative to oldTrigger.StartTimeUtc
            // to be able to handle misfiring for an existing trigger that has never been executed before.
            ((IOperableTrigger) trigger).NextFireTimeUtc = trigger.GetFireTimeAfter(oldTriggerPreviousFireTime ?? oldTrigger.StartTimeUtc);
        }
    }

    /// <summary>
    /// Gives a re-applied declared trigger the run state of the trigger it replaces, which a start would
    /// otherwise reset.
    /// </summary>
    /// <remarks>
    /// Re-applying a declared trigger is the same trigger again, not a new one. An application's own
    /// <c>RescheduleJob</c> does not come through here, and its new trigger starts with no run state.
    /// </remarks>
    private void KeepRunState(IMutableTrigger trigger, ITrigger oldTrigger)
    {
        // The time it last fired, whatever the relative-scheduling setting says (#1834, #4122).
        if (oldTrigger.PreviousFireTimeUtc is { } storedPreviousFireTime && trigger.PreviousFireTimeUtc is null)
        {
            IOperableTrigger operableTrigger = (IOperableTrigger) trigger;

            // RescheduleJob moves the start time of a simple trigger that has never fired up to now, and
            // a previous fire time would stop it. Moved here first, the next fire time stays what it was.
            QuartzScheduler.AdjustSimpleTriggerStartTimeIfInPast(operableTrigger, timeProvider);
            operableTrigger.PreviousFireTimeUtc = storedPreviousFireTime;
        }

        // How many times it has fired and a retry it is waiting on, while its schedule is the stored one
        // (#4128). A changed schedule is a new trigger, and starts fresh.
        if (trigger is TriggerBase reapplied)
        {
            reapplied.CarryRunStateFrom(oldTrigger);
        }
    }

    protected virtual Dictionary<JobKey, List<IMutableTrigger>> BuildTriggersByFullyQualifiedJobNameMap(IReadOnlyCollection<ITrigger> triggers)
    {
        Dictionary<JobKey, List<IMutableTrigger>> triggersByFQJobName = new Dictionary<JobKey, List<IMutableTrigger>>();

        foreach (IMutableTrigger trigger in triggers)
        {
            if (!triggersByFQJobName.TryGetValue(trigger.JobKey, out var triggersOfJob))
            {
                triggersOfJob = new List<IMutableTrigger>();
                triggersByFQJobName[trigger.JobKey] = triggersOfJob;
            }

            triggersOfJob.Add(trigger);
        }

        return triggersByFQJobName;
    }

    private static async ValueTask<bool> JobHasNoTriggers(
        IScheduler scheduler,
        JobKey jobKey,
        CancellationToken cancellationToken)
    {
        PagedResult<TriggerHeader> triggers = await scheduler
            .QueryTriggers(new TriggerQuery { Job = jobKey, Take = 0, IncludeTotalCount = true }, cancellationToken)
            .ConfigureAwait(false);
        return triggers.TotalCount == 0;
    }

    protected async ValueTask ExecutePreProcessCommands(
        IScheduler scheduler,
        CancellationToken cancellationToken = default)
    {
        foreach (string group in jobGroupsToDelete)
        {
            if (group == "*")
            {
                logger.DeletingAllJobsInAllGroups();
                // deliberately unbounded: deleting only the first page would leave survivors behind
                PagedResult<JobHeader> allJobs = await scheduler.QueryJobs(new JobQuery { Take = PagedQuery.All }, cancellationToken).ConfigureAwait(false);
                foreach (JobHeader job in allJobs.Items)
                {
                    if (!jobGroupsToNeverDelete.Contains(job.Key.Group))
                    {
                        await scheduler.DeleteJob(job.Key, cancellationToken).ConfigureAwait(false);
                    }
                }
            }
            else
            {
                if (!jobGroupsToNeverDelete.Contains(group))
                {
                    logger.DeletingAllJobsInGroup(group);
                    foreach (JobKey key in await scheduler.GetJobKeys(GroupMatcher<JobKey>.GroupEquals(group), cancellationToken).ConfigureAwait(false))
                    {
                        await scheduler.DeleteJob(key, cancellationToken).ConfigureAwait(false);
                    }
                }
            }
        }

        foreach (string group in triggerGroupsToDelete)
        {
            if (group == "*")
            {
                logger.DeletingAllTriggersInAllGroups();
                // deliberately unbounded: unscheduling only the first page would leave survivors behind
                PagedResult<TriggerHeader> allTriggers = await scheduler.QueryTriggers(new TriggerQuery { Take = PagedQuery.All }, cancellationToken).ConfigureAwait(false);
                foreach (TriggerHeader trigger in allTriggers.Items)
                {
                    if (!triggerGroupsToNeverDelete.Contains(trigger.Key.Group))
                    {
                        await scheduler.UnscheduleJob(trigger.Key, cancellationToken).ConfigureAwait(false);
                    }
                }
            }
            else
            {
                if (!triggerGroupsToNeverDelete.Contains(group))
                {
                    logger.DeletingAllTriggersInGroup(group);
                    foreach (TriggerKey key in await scheduler.GetTriggerKeys(GroupMatcher<TriggerKey>.GroupEquals(group), cancellationToken).ConfigureAwait(false))
                    {
                        await scheduler.UnscheduleJob(key, cancellationToken).ConfigureAwait(false);
                    }
                }
            }
        }

        foreach (JobKey key in jobsToDelete)
        {
            if (!jobGroupsToNeverDelete.Contains(key.Group))
            {
                logger.DeletingJob(key);
                await scheduler.DeleteJob(key, cancellationToken).ConfigureAwait(false);
            }
        }

        foreach (TriggerKey key in triggersToDelete)
        {
            if (!triggerGroupsToNeverDelete.Contains(key.Group))
            {
                logger.DeletingTrigger(key);
                await scheduler.UnscheduleJob(key, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Adds a detected validation exception.
    /// </summary>
    /// <param name="e">The exception.</param>
    protected virtual void AddValidationException(XmlException e)
    {
        validationExceptions.Add(e);
    }

    /// <summary>
    /// Resets the number of detected validation exceptions.
    /// </summary>
    protected virtual void ClearValidationExceptions()
    {
        validationExceptions.Clear();
    }

    /// <summary>
    /// Throws a SchedulingDataValidationException if the number of validationExceptions
    /// detected is greater than zero.
    /// </summary>
    /// <exception cref="SchedulingDataValidationException">
    /// DTD validation exception.
    /// </exception>
    protected virtual void MaybeThrowValidationException()
    {
        if (validationExceptions.Count > 0)
        {
            throw new SchedulingDataValidationException(validationExceptions);
        }
    }

    public void AddJobGroupToNeverDelete(string jobGroupName)
    {
        jobGroupsToNeverDelete.Add(jobGroupName);
    }

    public void AddTriggerGroupToNeverDelete(string triggerGroupName)
    {
        triggerGroupsToNeverDelete.Add(triggerGroupName);
    }
}