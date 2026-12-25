---
title: Find a 3.x name
description: "Every public 3.x name that is gone, renamed or moved in 4.x, in alphabetical order, with what to write instead."
---

Search this page for the name in the compile error. A name with a dot is a member of the type before the dot.
"None" means that nothing replaces it.

No missing name in the error? See [sealed classes](#sealed), [names that collide](#collisions) and [parameter names](#parameters).

| 3.x | 4.x | Page |
|---|---|---|
| `AbstractTrigger` | `TriggerBase` | [Schedules](schedules.md) |
| `AbstractTrigger.CompareTo` | `Key.CompareTo` | [Schedules](schedules.md) |
| `AbstractTrigger.FullJobName` | `JobKey.ToString()` | [Schedules](schedules.md) |
| `AbstractTrigger.FullName` | `Key.ToString()` | [Schedules](schedules.md) |
| `AbstractTrigger.Group` | `Key.Group` | [Schedules](schedules.md) |
| `AbstractTrigger.JobGroup` | `JobKey.Group` | [Schedules](schedules.md) |
| `AbstractTrigger.JobName` | `JobKey.Name` | [Schedules](schedules.md) |
| `AbstractTrigger.Name` | `Key.Name` | [Schedules](schedules.md) |
| `AdoConstants.AliasColumnNextFireTime` | None | [Stores](job-stores.md) |
| `AdoConstants.ColumnMifireInstruction` | `ColumnMisfireInstruction` | [Stores](job-stores.md) |
| `AdoJobStoreUtil` | None: internal | [Stores](job-stores.md) |
| `AdoProviderExtensions` | `PersistentStoreBuilderExtensions` | [Configuration](configuration.md) |
| `AdoProviderExtensions.UseMicrosoftSQLite` | `UseSqlite` | [Configuration](configuration.md) |
| `AdoProviderExtensions.UseSQLite` | `UseSystemDataSqlite` | [Configuration](configuration.md) |
| `AdoProviderOptionsExtensions` | `DataSourceOptions.UseRegisteredDataSource` | [Configuration](configuration.md) |
| `AdoUtil` | None: internal | [Stores](job-stores.md) |
| `AndMatcher<T>` | In `Quartz` | [Listeners](listeners.md) |
| `AndMatcher<T>.And` | `left.And(right)` | [Listeners](listeners.md) |
| `AnnualCalendar.SetDayExcluded` | `AddExcludedDay` or `RemoveExcludedDay` | [Schedules](schedules.md) |
| `BinaryObjectSerializer` | `SystemTextJsonObjectSerializer` | [Serialization](serialization.md) |
| `BroadcastJobListener` | Register each listener | [Listeners](listeners.md) |
| `BroadcastSchedulerListener` | Register each listener | [Listeners](listeners.md) |
| `BroadcastTriggerListener` | Register each listener | [Listeners](listeners.md) |
| `CalendarDetailDto` | `ICalendar` | [HTTP API](http-api.md) |
| `CalendarIntervalScheduleBuilder.WithIntervalInDays` | `WithInterval(n, IntervalUnit.Day)` | [Schedules](schedules.md) |
| `CalendarIntervalScheduleBuilder.WithIntervalInHours` | `WithInterval(n, IntervalUnit.Hour)` | [Schedules](schedules.md) |
| `CalendarIntervalScheduleBuilder.WithIntervalInMinutes` | `WithInterval(n, IntervalUnit.Minute)` | [Schedules](schedules.md) |
| `CalendarIntervalScheduleBuilder.WithIntervalInMonths` | `WithInterval(n, IntervalUnit.Month)` | [Schedules](schedules.md) |
| `CalendarIntervalScheduleBuilder.WithIntervalInSeconds` | `WithInterval(n, IntervalUnit.Second)` | [Schedules](schedules.md) |
| `CalendarIntervalScheduleBuilder.WithIntervalInWeeks` | `WithInterval(n, IntervalUnit.Week)` | [Schedules](schedules.md) |
| `CalendarIntervalScheduleBuilder.WithIntervalInYears` | `WithInterval(n, IntervalUnit.Year)` | [Schedules](schedules.md) |
| `CalendarIntervalScheduleBuilder.WithMisfireHandlingInstructionDoNothing` | `WithMisfireInstruction(CalendarIntervalTriggerMisfireInstruction.DoNothing)` | [Schedules](schedules.md) |
| `CalendarIntervalScheduleBuilder.WithMisfireHandlingInstructionFireAndProceed` | `WithMisfireInstruction(CalendarIntervalTriggerMisfireInstruction.FireAndProceed)` | [Schedules](schedules.md) |
| `CalendarIntervalScheduleBuilder.WithMisfireHandlingInstructionIgnoreMisfires` | `WithMisfireInstruction(CalendarIntervalTriggerMisfireInstruction.IgnoreMisfires)` | [Schedules](schedules.md) |
| `CalendarIntervalTriggerBuilderExtensions` | `TriggerConfiguratorExtensions` | [Schedules](schedules.md) |
| `CalendarIntervalTriggerSerializer` | In `Quartz.Serialization.Newtonsoft.Triggers` or `Quartz.Serialization.SystemTextJson.Triggers` | [Serialization](serialization.md) |
| `CalendarSerializer<T>` | In `Quartz.Serialization.Newtonsoft.Calendars` or `Quartz.Serialization.SystemTextJson.Calendars` | [Serialization](serialization.md) |
| `ConfigurationBasedDbMetadataFactory` | The metadata argument of `UseGenericDatabase` | [Stores](job-stores.md) |
| `ConnectionAndTransactionHolder.Commit` | None: internal | [Stores](job-stores.md) |
| `ConnectionAndTransactionHolder.Rollback` | None: internal | [Stores](job-stores.md) |
| `CronCalendar.SetCronExpressionString` | `CronExpression` | [Schedules](schedules.md) |
| `CronExpression.Clone` | Reuse the instance: it is immutable | [Cron](cron.md) |
| `CronExpression.GetExpressionSummary` | `CronExpressionString` | [Cron](cron.md) |
| `CronExpression.GetFinalFireTime` | None | [Cron](cron.md) |
| `CronExpression.GetTimeAfter` | `GetNextValidTimeAfter` | [Cron](cron.md) |
| `CronExpression.GetTimeBefore` | `GetPreviousValidTimeBefore` | [Cron](cron.md) |
| `CronExpression.IsValidExpression` | `CronExpression.TryParse` | [Cron](cron.md) |
| `CronExpression.MaxYear` | None | [Cron](cron.md) |
| `CronExpression.OnDeserialization` | None | [Cron](cron.md) |
| `CronExpression.TimeZone setter` | `WithTimeZone` | [Cron](cron.md) |
| `CronExpression.ValidateExpression` | `CronExpression.Parse` | [Cron](cron.md) |
| `CronExpressionBuilder.OnDayOfWeekIncrements` | `WithDayOfWeekIncrements` | [Cron](cron.md) |
| `CronExpressionBuilder.OnDayOfWeekRange` | `WithDayOfWeekRange` | [Cron](cron.md) |
| `CronExpressionBuilder.OnDaysOfWeek` | `WithDaysOfWeek` | [Cron](cron.md) |
| `CronScheduleBuilder.AtHourAndMinuteOnGivenDaysOfWeek` | `CronExpressionBuilder.Create().AtTime(…).WithDaysOfWeek(…)` | [Cron](cron.md) |
| `CronScheduleBuilder.CronSchedule` | `CronScheduleBuilder.Create` | [Cron](cron.md) |
| `CronScheduleBuilder.CronScheduleWithHash` | `CronScheduleBuilder.Create(CronExpression.ParseWithHash(…))` | [Cron](cron.md) |
| `CronScheduleBuilder.DailyAtHourAndMinute` | `CronExpressionBuilder.Create().AtTime(…)` | [Cron](cron.md) |
| `CronScheduleBuilder.MonthlyOnDayAndHourAndMinute` | `CronExpressionBuilder.Create().AtTime(…).WithDayOfMonth(…)` | [Cron](cron.md) |
| `CronScheduleBuilder.WeeklyOnDayAndHourAndMinute` | `CronExpressionBuilder.Create().AtTime(…).WithDaysOfWeek(…)` | [Cron](cron.md) |
| `CronScheduleBuilder.WithMisfireHandlingInstructionDoNothing` | `WithMisfireInstruction(CronTriggerMisfireInstruction.DoNothing)` | [Schedules](schedules.md) |
| `CronScheduleBuilder.WithMisfireHandlingInstructionFireAndProceed` | `WithMisfireInstruction(CronTriggerMisfireInstruction.FireAndProceed)` | [Schedules](schedules.md) |
| `CronScheduleBuilder.WithMisfireHandlingInstructionIgnoreMisfires` | `WithMisfireInstruction(CronTriggerMisfireInstruction.IgnoreMisfires)` | [Schedules](schedules.md) |
| `CronScheduleTriggerBuilderExtensions` | `TriggerConfiguratorExtensions` | [Schedules](schedules.md) |
| `CronTriggerImpl.GetTimeAfter` | `GetFireTimeAfter` | [Cron](cron.md) |
| `CronTriggerImpl.GetTimeBefore` | `GetPreviousValidTimeBefore` | [Cron](cron.md) |
| `CronTriggerImpl.YearToGiveupSchedulingAt` | None | [Cron](cron.md) |
| `CronTriggerSerializer` | In `Quartz.Serialization.Newtonsoft.Triggers` or `Quartz.Serialization.SystemTextJson.Triggers` | [Serialization](serialization.md) |
| `CurrentlyExecutingJobDto` | `FireInstanceDto` | [HTTP API](http-api.md) |
| `DailyCalendar.RangeEndingTime` | `TimeRange.End` | [Schedules](schedules.md) |
| `DailyCalendar.RangeStartingTime` | `TimeRange.Start` | [Schedules](schedules.md) |
| `DailyCalendar.SetTimeRange` | `TimeRange` | [Schedules](schedules.md) |
| `DailyTimeIntervalScheduleBuilder.AllDaysOfTheWeek` | `OnEveryDay()` | [Schedules](schedules.md) |
| `DailyTimeIntervalScheduleBuilder.MondayThroughFriday` | `OnMondayThroughFriday()` | [Schedules](schedules.md) |
| `DailyTimeIntervalScheduleBuilder.SaturdayAndSunday` | `OnSaturdayAndSunday()` | [Schedules](schedules.md) |
| `DailyTimeIntervalScheduleBuilder.WithIntervalInHours` | `WithInterval(n, IntervalUnit.Hour)` | [Schedules](schedules.md) |
| `DailyTimeIntervalScheduleBuilder.WithIntervalInMinutes` | `WithInterval(n, IntervalUnit.Minute)` | [Schedules](schedules.md) |
| `DailyTimeIntervalScheduleBuilder.WithIntervalInSeconds` | `WithInterval(n, IntervalUnit.Second)` | [Schedules](schedules.md) |
| `DailyTimeIntervalScheduleBuilder.WithMisfireHandlingInstructionDoNothing` | `WithMisfireInstruction(DailyTimeIntervalTriggerMisfireInstruction.DoNothing)` | [Schedules](schedules.md) |
| `DailyTimeIntervalScheduleBuilder.WithMisfireHandlingInstructionFireAndProceed` | `WithMisfireInstruction(DailyTimeIntervalTriggerMisfireInstruction.FireAndProceed)` | [Schedules](schedules.md) |
| `DailyTimeIntervalScheduleBuilder.WithMisfireHandlingInstructionIgnoreMisfires` | `WithMisfireInstruction(DailyTimeIntervalTriggerMisfireInstruction.IgnoreMisfires)` | [Schedules](schedules.md) |
| `DailyTimeIntervalTriggerBuilderExtensions` | `TriggerConfiguratorExtensions` | [Schedules](schedules.md) |
| `DailyTimeIntervalTriggerSerializer` | In `Quartz.Serialization.Newtonsoft.Triggers` or `Quartz.Serialization.SystemTextJson.Triggers` | [Serialization](serialization.md) |
| `DashboardHistoryEntry.DurationMs` | `Duration`, a `TimeSpan` | [HTTP API](http-api.md) |
| `DashboardHistoryPage` | `PagedResult<DashboardHistoryEntry>` | [HTTP API](http-api.md) |
| `DataReaderExtensions` | None: internal | [Stores](job-stores.md) |
| `DateBuilder.DateOf` | `DateBuilder.Create()` | [Schedules](schedules.md) |
| `DateBuilder.EvenHourDate` | Round the `DateTimeOffset` yourself | [Schedules](schedules.md) |
| `DateBuilder.EvenHourDateAfterNow` | Round the `DateTimeOffset` yourself | [Schedules](schedules.md) |
| `DateBuilder.EvenHourDateBefore` | Round the `DateTimeOffset` yourself | [Schedules](schedules.md) |
| `DateBuilder.EvenMinuteDate` | Round the `DateTimeOffset` yourself | [Schedules](schedules.md) |
| `DateBuilder.EvenMinuteDateAfterNow` | Round the `DateTimeOffset` yourself | [Schedules](schedules.md) |
| `DateBuilder.EvenMinuteDateBefore` | Round the `DateTimeOffset` yourself | [Schedules](schedules.md) |
| `DateBuilder.EvenSecondDate` | Round the `DateTimeOffset` yourself | [Schedules](schedules.md) |
| `DateBuilder.EvenSecondDateAfterNow` | Round the `DateTimeOffset` yourself | [Schedules](schedules.md) |
| `DateBuilder.EvenSecondDateBefore` | Round the `DateTimeOffset` yourself | [Schedules](schedules.md) |
| `DateBuilder.FutureDate` | `DateTimeOffset.UtcNow.Add…` | [Schedules](schedules.md) |
| `DateBuilder.NewDate` | `DateBuilder.Create()` | [Schedules](schedules.md) |
| `DateBuilder.NewDateInTimeZone` | `DateBuilder.CreateInTimeZone` | [Schedules](schedules.md) |
| `DateBuilder.NextGivenMinuteDate` | Round the `DateTimeOffset` yourself | [Schedules](schedules.md) |
| `DateBuilder.NextGivenSecondDate` | Round the `DateTimeOffset` yourself | [Schedules](schedules.md) |
| `DateBuilder.TodayAt` | `DateBuilder.Create().AtHourMinuteAndSecond(h, m, s).Build()` | [Schedules](schedules.md) |
| `DateBuilder.TomorrowAt` | As `DateBuilder.TodayAt`, then `.AddDays(1)` | [Schedules](schedules.md) |
| `DateBuilder.ValidateDayOfMonth` | None | [Schedules](schedules.md) |
| `DateBuilder.ValidateHour` | None | [Schedules](schedules.md) |
| `DateBuilder.ValidateMinute` | None | [Schedules](schedules.md) |
| `DateBuilder.ValidateMonth` | None | [Schedules](schedules.md) |
| `DateBuilder.ValidateSecond` | None | [Schedules](schedules.md) |
| `DateBuilder.ValidateYear` | None | [Schedules](schedules.md) |
| `DBConnectionManager` | `UseConnectionProvider`, then resolve `IDbProvider` | [Stores](job-stores.md) |
| `DbMetadata.DbBinaryType` | None: internal | [Stores](job-stores.md) |
| `DbMetadata.Init` | None: use an object initializer | [Stores](job-stores.md) |
| `DbMetadata.ParameterDbTypeProperty` | None: internal | [Stores](job-stores.md) |
| `DbMetadata.ParameterIsNullableProperty` | None | [Stores](job-stores.md) |
| `DbMetadataFactory` | The metadata argument of `UseGenericDatabase` | [Stores](job-stores.md) |
| `DbProvider.CreateParameter` | `CreateCommand().CreateParameter()` | [Stores](job-stores.md) |
| `DbProvider.Initialize` | None: use the constructor | [Stores](job-stores.md) |
| `DbProvider.RegisterDbMetadata` | The metadata argument of `UseGenericDatabase` | [Stores](job-stores.md) |
| `DBSemaphore` | `DbLockHandler` | [Stores](job-stores.md) |
| `DBSemaphore.ExecuteSQL` | `ExecuteSql` | [Stores](job-stores.md) |
| `DBSemaphore.InsertSQL` | `InsertSql` | [Stores](job-stores.md) |
| `DBSemaphore.ObtainLock` | `AcquireLock` | [Stores](job-stores.md) |
| `DBSemaphore.SchedName` | `SchedulerName` | [Stores](job-stores.md) |
| `DBSemaphore.SQL` | `LockSql` | [Stores](job-stores.md) |
| `DedicatedThreadPool` | `UseDefaultThreadPool`, or your own `IThreadPool` | [Stores](job-stores.md) |
| `DefaultThreadPool` | In `Quartz.Impl` | [Stores](job-stores.md) |
| `DelegateInitializationArgs` | `DriverDelegateContext` | [Stores](job-stores.md) |
| `DiagnosticHeaders` | `ActivityTags` | [Telemetry](telemetry.md) |
| `DictionaryExtensions` | None | [Jobs](jobs.md) |
| `DirectoryScanJob` | In `Quartz.Jobs` | [Jobs](jobs.md) |
| `DirectoryScanJob.GetUpdatedOrNewFiles` | None | [Jobs](jobs.md) |
| `DirectSchedulerFactory` | `QuartzSchedulerBuilder` | [Configuration](configuration.md) |
| `DirtyFlagMap.ClearDirtyFlag` | None: internal | [Jobs](jobs.md) |
| `DirtyFlagMap.Clone` | `new JobDataMap(map)` | [Jobs](jobs.md) |
| `DirtyFlagMap.Dirty` | None: internal | [Jobs](jobs.md) |
| `DirtyFlagMap.EntrySet` | `foreach` over the map | [Jobs](jobs.md) |
| `DirtyFlagMap.KeySet` | `Keys` | [Jobs](jobs.md) |
| `DirtyFlagMap.Put` | `map[key] = value` | [Jobs](jobs.md) |
| `DirtyFlagMap.PutAll` | `map[key] = value` in a loop | [Jobs](jobs.md) |
| `DirtyFlagMap.WrappedMap` | The map itself | [Jobs](jobs.md) |
| `DirtyFlagMap<T>` | `JobDataMap` or `SchedulerContext` | [Jobs](jobs.md) |
| `EmbeddedAssemblyResourceDbMetadataFactory` | The metadata argument of `UseGenericDatabase` | [Stores](job-stores.md) |
| `EverythingMatcher<T>` | In `Quartz` | [Listeners](listeners.md) |
| `EverythingMatcher<T>.AllJobs` | `Matchers.AllJobs()` | [Listeners](listeners.md) |
| `EverythingMatcher<T>.AllTriggers` | `Matchers.AllTriggers()` | [Listeners](listeners.md) |
| `FileScanJob` | In `Quartz.Jobs` | [Jobs](jobs.md) |
| `FileScanJob.GetLastModifiedDate` | `GetLastModifiedTime` | [Jobs](jobs.md) |
| `FileUtil` | None: internal | [Jobs](jobs.md) |
| `GroupMatcher<T>` | In `Quartz` | [Listeners](listeners.md) |
| `HolidayCalendar.AddExcludedDate` | `AddExcludedDay(DateOnly)` | [Schedules](schedules.md) |
| `HolidayCalendar.ExcludedDates` | `DaysExcluded` | [Schedules](schedules.md) |
| `HolidayCalendar.RemoveExcludedDate` | `RemoveExcludedDay(DateOnly)` | [Schedules](schedules.md) |
| `HostNameBasedIdGenerator` | In `Quartz.Impl` | [Configuration](configuration.md) |
| `HostnameInstanceIdGenerator` | Your own `IInstanceIdGenerator` | [Configuration](configuration.md) |
| `ICalendarSerializer` | In `Quartz.Serialization.Newtonsoft.Calendars` or `Quartz.Serialization.SystemTextJson.Calendars` | [Serialization](serialization.md) |
| `ICancellableJobExecutionContext` | `IScheduler.Interrupt` | [Jobs](jobs.md) |
| `ICronTrigger.GetExpressionSummary` | `CronExpressionString` | [Cron](cron.md) |
| `IDashboardAuthorizationFilter` | `QuartzDashboardOptions.AuthorizationPolicy` | [HTTP API](http-api.md) |
| `IDbConnectionManager` | `UseConnectionProvider`, then resolve `IDbProvider` | [Stores](job-stores.md) |
| `IDbProvider.Initialize` | None: use the constructor | [Stores](job-stores.md) |
| `IDirectoryProvider` | In `Quartz.Jobs` | [Jobs](jobs.md) |
| `IDirectoryScanListener` | In `Quartz.Jobs` | [Jobs](jobs.md) |
| `IDriverDelegate.DeleteAllPausedTriggerGroups` | None | [Stores](job-stores.md) |
| `IDriverDelegate.DeleteFiredTriggers(conn, instanceId)` | `DeleteFiredTriggers(conn, FiredTriggerQuery)` | [Stores](job-stores.md) |
| `IDriverDelegate.DeletePausedTriggerGroup(conn, groupName)` | The same, with a `GroupMatcher<TriggerKey>` | [Stores](job-stores.md) |
| `IDriverDelegate.HasMisfiredTriggersInState` | None | [Stores](job-stores.md) |
| `IDriverDelegate.IsExistingTriggerGroup` | None | [Stores](job-stores.md) |
| `IDriverDelegate.SelectCalendars` | `SelectCalendarNames` | [Stores](job-stores.md) |
| `IDriverDelegate.SelectFiredTriggerRecordsByJob` | `SelectFiredTriggerRecords(conn, FiredTriggerQuery)` | [Stores](job-stores.md) |
| `IDriverDelegate.SelectInstancesFiredTriggerRecords` | `SelectFiredTriggerRecords(conn, FiredTriggerQuery)` | [Stores](job-stores.md) |
| `IDriverDelegate.SelectJobExecutionCount` | None | [Stores](job-stores.md) |
| `IDriverDelegate.SelectJobsInGroup` | `SelectJobKeysInGroup` | [Stores](job-stores.md) |
| `IDriverDelegate.SelectMisfiredTriggers` | None | [Stores](job-stores.md) |
| `IDriverDelegate.SelectMisfiredTriggersInGroupInState` | None | [Stores](job-stores.md) |
| `IDriverDelegate.SelectNumCalendars` | None | [Stores](job-stores.md) |
| `IDriverDelegate.SelectNumJobs` | None | [Stores](job-stores.md) |
| `IDriverDelegate.SelectNumTriggers` | None | [Stores](job-stores.md) |
| `IDriverDelegate.SelectNumTriggersForJob` | `CountTriggersForJob` | [Stores](job-stores.md) |
| `IDriverDelegate.SelectPausedTriggerGroups` | `SelectTriggerGroups(conn, TriggerGroupQuery)` | [Stores](job-stores.md) |
| `IDriverDelegate.SelectTriggerForFireTime` | None | [Stores](job-stores.md) |
| `IDriverDelegate.SelectTriggerGroups(conn, matcher)` | `SelectTriggerGroupNames` | [Stores](job-stores.md) |
| `IDriverDelegate.SelectTriggerNamesForJob` | `SelectTriggerKeysForJob` | [Stores](job-stores.md) |
| `IDriverDelegate.SelectTriggersInGroup` | `SelectTriggerKeysInGroup` | [Stores](job-stores.md) |
| `IDriverDelegate.SelectTriggerStatus` | `SelectTriggerHeader` | [Stores](job-stores.md) |
| `IDriverDelegate.SelectTriggerToAcquire` | `SelectTriggersToAcquire` | [Stores](job-stores.md) |
| `IDriverDelegate.UpdateFiredTrigger` | `ApplyTriggerFired` | [Stores](job-stores.md) |
| `IDriverDelegate.UpdateTriggerPreferredNode` | `UpdateTriggerPreferredNodeConditional` | [Stores](job-stores.md) |
| `IFileScanListener` | In `Quartz.Jobs` | [Jobs](jobs.md) |
| `IInstanceIdGenerator` | In `Quartz.Extensibility` | [Configuration](configuration.md) |
| `IJobConfigurator` | `IJobConfigurator<TJob>` | [Jobs](jobs.md) |
| `IJobDiagnosticData` | `IJobExecutionContext` | [Telemetry](telemetry.md) |
| `IJobExecutionContext.Get` | `Result`, or `JobDataMap` | [Jobs](jobs.md) |
| `IJobExecutionContext.Put` | `Result`, or `JobDataMap` | [Jobs](jobs.md) |
| `IJobFactory` | In `Quartz.Extensibility` | [Jobs](jobs.md) |
| `IJobFactory.NewJob` | `CreateJob` | [Jobs](jobs.md) |
| `IJobRunShellFactory` | None: internal | [Jobs](jobs.md) |
| `IJobStore` | In `Quartz.Extensibility` | [Stores](job-stores.md) |
| `IJobStore.CalendarExists` | `Exists` | [Stores](job-stores.md) |
| `IJobStore.CheckExists` | `Exists` | [Stores](job-stores.md) |
| `IJobStore.ClearAllSchedulingData` | `Clear` | [Stores](job-stores.md) |
| `IJobStore.GetCalendarNames` | `QueryCalendarNames` | [Stores](job-stores.md) |
| `IJobStore.GetJobGroupNames` | `QueryJobGroups` | [Stores](job-stores.md) |
| `IJobStore.GetJobKeys` | `QueryJobs` | [Stores](job-stores.md) |
| `IJobStore.GetNumberOfCalendars` | `QueryCalendarNames` with `IncludeTotalCount` | [Stores](job-stores.md) |
| `IJobStore.GetNumberOfJobs` | `QueryJobs` with `IncludeTotalCount` | [Stores](job-stores.md) |
| `IJobStore.GetNumberOfTriggers` | `QueryTriggers` with `IncludeTotalCount` | [Stores](job-stores.md) |
| `IJobStore.GetPausedTriggerGroups` | `QueryTriggerGroups` | [Stores](job-stores.md) |
| `IJobStore.GetTriggerGroupNames` | `QueryTriggerGroups` | [Stores](job-stores.md) |
| `IJobStore.GetTriggerKeys` | `QueryTriggers` | [Stores](job-stores.md) |
| `IJobStore.InstanceId` | The `SchedulerIdentity` that `Initialize` gets | [Stores](job-stores.md) |
| `IJobStore.InstanceName` | The `SchedulerIdentity` that `Initialize` gets | [Stores](job-stores.md) |
| `IJobStore.IsJobGroupPaused` | `QueryJobGroups` | [Stores](job-stores.md) |
| `IJobStore.IsTriggerGroupPaused` | `QueryTriggerGroups` | [Stores](job-stores.md) |
| `IJobStore.RemoveCalendar` | `DeleteCalendar` | [Stores](job-stores.md) |
| `IJobStore.RemoveJob` | `DeleteJob` | [Stores](job-stores.md) |
| `IJobStore.RemoveJobs` | `DeleteJobs` | [Stores](job-stores.md) |
| `IJobStore.RemoveTrigger` | `DeleteTrigger` | [Stores](job-stores.md) |
| `IJobStore.RemoveTriggers` | `DeleteTriggers` | [Stores](job-stores.md) |
| `IJobStore.RetrieveCalendar` | `GetCalendar` | [Stores](job-stores.md) |
| `IJobStore.RetrieveJob` | `GetJob` | [Stores](job-stores.md) |
| `IJobStore.RetrieveTrigger` | `GetTrigger` | [Stores](job-stores.md) |
| `IJobStore.StoreCalendar` | `AddCalendar` | [Stores](job-stores.md) |
| `IJobStore.StoreJob` | `AddJob` | [Stores](job-stores.md) |
| `IJobStore.StoreJobAndTrigger` | `ScheduleJob` | [Stores](job-stores.md) |
| `IJobStore.StoreJobsAndTriggers` | `ScheduleJobs` | [Stores](job-stores.md) |
| `IJobStore.StoreTrigger` | `AddTrigger` | [Stores](job-stores.md) |
| `IJobStore.ThreadPoolSize` | The `SchedulerIdentity` that `Initialize` gets | [Stores](job-stores.md) |
| `IJobWrapper` | `JobScope.State` | [Jobs](jobs.md) |
| `IListenerManager.AddJobListenerMatcher` | `AddJobListener(listener, matchers)` | [Listeners](listeners.md) |
| `IListenerManager.AddTriggerListenerMatcher` | `AddTriggerListener(listener, matchers)` | [Listeners](listeners.md) |
| `IListenerManager.GetJobListenerMatchers` | None | [Listeners](listeners.md) |
| `IListenerManager.GetTriggerListenerMatchers` | None | [Listeners](listeners.md) |
| `IListenerManager.RemoveJobListenerMatcher` | `AddJobListener(listener, matchers)` | [Listeners](listeners.md) |
| `IListenerManager.RemoveTriggerListenerMatcher` | `AddTriggerListener(listener, matchers)` | [Listeners](listeners.md) |
| `IListenerManager.SetJobListenerMatchers` | `AddJobListener(listener, matchers)` | [Listeners](listeners.md) |
| `IListenerManager.SetTriggerListenerMatchers` | `AddTriggerListener(listener, matchers)` | [Listeners](listeners.md) |
| `ILogProvider` | `ILoggerFactory` | [Telemetry](telemetry.md) |
| `IMutableTrigger` | In `Quartz.Extensibility` | [Schedules](schedules.md) |
| `IMutableTrigger.MisfireInstruction` | `MisfireInstructionCode` | [Schedules](schedules.md) |
| `InProcessQuartzApiClient` | Resolve `IQuartzApiClient` | [HTTP API](http-api.md) |
| `InternalTriggerState` | `StoredTriggerState` | [Stores](job-stores.md) |
| `IObjectSerializer` | In `Quartz.Extensibility` | [Stores](job-stores.md) |
| `IObjectSerializer.DeSerialize` | `Deserialize` | [Stores](job-stores.md) |
| `IObjectSerializer.Initialize` | None: use the constructor | [Stores](job-stores.md) |
| `IOperableTrigger` | In `Quartz.Extensibility` | [Schedules](schedules.md) |
| `IOperableTrigger.SetNextFireTimeUtc` | `NextFireTimeUtc` | [Schedules](schedules.md) |
| `IOperableTrigger.SetPreviousFireTimeUtc` | `PreviousFireTimeUtc` | [Schedules](schedules.md) |
| `IPropertyConfigurationRoot` | Typed options | [Configuration](configuration.md) |
| `IPropertyConfigurer` | Typed options | [Configuration](configuration.md) |
| `IPropertySetter` | Typed options | [Configuration](configuration.md) |
| `IQuartzApiClientExecutionLimits` | `IQuartzApiClient` | [HTTP API](http-api.md) |
| `IRemotableQuartzScheduler` | None | [Scheduler](scheduler.md) |
| `IRemotableSchedulerProxyFactory` | The `Quartz.HttpClient` package | [Scheduler](scheduler.md) |
| `IScheduler.CheckExists` | `Exists` | [Scheduler](scheduler.md) |
| `IScheduler.GetCurrentlyExecutingJobs` | `QueryFireInstances` | [Scheduler](scheduler.md) |
| `IScheduler.GetMetaData` | `GetMetadata` | [Scheduler](scheduler.md) |
| `IScheduler.InStandbyMode` | `Status` | [Scheduler](scheduler.md) |
| `IScheduler.IsShutdown` | `Status is SchedulerStatus.Shutdown` | [Scheduler](scheduler.md) |
| `IScheduler.IsStarted` | `Status is not SchedulerStatus.Created` | [Scheduler](scheduler.md) |
| `IScheduler.JobFactory` | `IQuartzBuilder.UseJobFactory` | [Scheduler](scheduler.md) |
| `IScheduler.PauseJobs(GroupMatcher)` | `PauseJobGroups` | [Scheduler](scheduler.md) |
| `IScheduler.PauseTriggers(GroupMatcher)` | `PauseTriggerGroups` | [Scheduler](scheduler.md) |
| `IScheduler.ResumeJobs(GroupMatcher)` | `ResumeJobGroups` | [Scheduler](scheduler.md) |
| `IScheduler.ResumeTriggers(GroupMatcher)` | `ResumeTriggerGroups` | [Scheduler](scheduler.md) |
| `ISchedulerExporter` | `AddQuartzHttpApi` | [Scheduler](scheduler.md) |
| `ISchedulerListener.SchedulerShuttingdown` | `SchedulerShuttingDown` | [Listeners](listeners.md) |
| `ISchedulerPlugin` | In `Quartz.Extensibility` | [Listeners](listeners.md) |
| `ISchedulerRepository` | In `Quartz.Extensibility` | [Configuration](configuration.md) |
| `ISchedulerSignaler` | In `Quartz.Extensibility` | [Stores](job-stores.md) |
| `ISchedulerSignaler.NotifySchedulerListenersError` | The same, with a `SchedulerErrorContext` | [Stores](job-stores.md) |
| `ISemaphore` | `ILockHandler` | [Stores](job-stores.md) |
| `ISemaphore.ObtainLock` | `AcquireLock` | [Stores](job-stores.md) |
| `IServiceCollectionQuartzConfigurator` | `IQuartzBuilder` | [Configuration](configuration.md) |
| `IServiceCollectionQuartzConfigurator.CheckConfiguration` | The key `quartz.checkConfiguration` | [Configuration](configuration.md) |
| `IServiceCollectionQuartzConfigurator.InterruptJobsOnShutdown` | `QuartzSchedulerOptions.ShutdownJobInterruption` | [Configuration](configuration.md) |
| `IServiceCollectionQuartzConfigurator.InterruptJobsOnShutdownWithWait` | `QuartzSchedulerOptions.ShutdownJobInterruption` | [Configuration](configuration.md) |
| `IServiceCollectionQuartzConfigurator.MaxBatchSize` | `QuartzSchedulerOptions.MaxBatchSize` | [Configuration](configuration.md) |
| `IServiceCollectionQuartzConfigurator.MisfireThreshold` | `MisfireThreshold` of the store options | [Configuration](configuration.md) |
| `IServiceCollectionQuartzConfigurator.SchedulerId` | `QuartzSchedulerOptions.InstanceId` | [Configuration](configuration.md) |
| `IServiceCollectionQuartzConfigurator.SchedulerName` | `QuartzSchedulerOptions.InstanceName` | [Configuration](configuration.md) |
| `IServiceCollectionQuartzConfigurator.UseDedicatedThreadPool` | `UseDefaultThreadPool` | [Configuration](configuration.md) |
| `IServiceCollectionQuartzConfigurator.UseMicrosoftDependencyInjectionJobFactory` | None: it is the default | [Configuration](configuration.md) |
| `IServiceCollectionQuartzConfigurator.UseZeroSizeThreadPool` | `UseThreadPool<ZeroSizeThreadPool>()` | [Configuration](configuration.md) |
| `ITablePrefixAware` | `ILockHandler.Initialize(LockHandlerContext)` | [Stores](job-stores.md) |
| `IThreadPool` | In `Quartz.Extensibility` | [Stores](job-stores.md) |
| `IThreadPool.BlockForAvailableThreads` | `WaitForAvailableThreads` | [Stores](job-stores.md) |
| `IThreadPool.InstanceId` | None | [Stores](job-stores.md) |
| `IThreadPool.InstanceName` | None | [Stores](job-stores.md) |
| `IThreadPool.RunInThread` | `TryRun` | [Stores](job-stores.md) |
| `ITrigger.GetMayFireAgain` | `MayFireAgain` | [Schedules](schedules.md) |
| `ITrigger.GetNextFireTimeUtc` | `NextFireTimeUtc` | [Schedules](schedules.md) |
| `ITrigger.GetPreviousFireTimeUtc` | `PreviousFireTimeUtc` | [Schedules](schedules.md) |
| `ITrigger.HasMillisecondPrecision` | None: `protected` on `TriggerBase` | [Schedules](schedules.md) |
| `ITrigger.MisfireInstruction` | `MisfireInstructionCode` | [Schedules](schedules.md) |
| `ITriggerSerializer` | In `Quartz.Serialization.Newtonsoft.Triggers` or `Quartz.Serialization.SystemTextJson.Triggers` | [Serialization](serialization.md) |
| `ITypeLoadHelper` | `ITypeLoader` | [Stores](job-stores.md) |
| `JobAutoInterruptOptions` | `AddJobTimeout(TimeSpan)` | [Listeners](listeners.md) |
| `JobBuilder.CreateForAsync` | `JobBuilder.Create<T>()` | [Jobs](jobs.md) |
| `JobChainingJobListener` | In `Quartz.Listeners` | [Listeners](listeners.md) |
| `JobDataMap.GetBooleanValue` | `GetBoolean` | [Jobs](jobs.md) |
| `JobDataMap.GetBooleanValueFromString` | `GetBoolean` | [Jobs](jobs.md) |
| `JobDataMap.GetCharFromString` | `Get<char>` | [Jobs](jobs.md) |
| `JobDataMap.GetDateTimeOffsetValue` | `GetDateTimeOffset` | [Jobs](jobs.md) |
| `JobDataMap.GetDateTimeOffsetValueFromString` | `GetDateTimeOffset` | [Jobs](jobs.md) |
| `JobDataMap.GetDateTimeValue` | `Get<DateTime>` | [Jobs](jobs.md) |
| `JobDataMap.GetDateTimeValueFromString` | `Get<DateTime>` | [Jobs](jobs.md) |
| `JobDataMap.GetDoubleValue` | `GetDouble` | [Jobs](jobs.md) |
| `JobDataMap.GetDoubleValueFromString` | `GetDouble` | [Jobs](jobs.md) |
| `JobDataMap.GetFloatValue` | `GetFloat` | [Jobs](jobs.md) |
| `JobDataMap.GetFloatValueFromString` | `GetFloat` | [Jobs](jobs.md) |
| `JobDataMap.GetGuidValue` | `Get<Guid>` | [Jobs](jobs.md) |
| `JobDataMap.GetGuidValueFromString` | `Get<Guid>` | [Jobs](jobs.md) |
| `JobDataMap.GetIntValue` | `GetInt` | [Jobs](jobs.md) |
| `JobDataMap.GetIntValueFromString` | `GetInt` | [Jobs](jobs.md) |
| `JobDataMap.GetLongValue` | `GetLong` | [Jobs](jobs.md) |
| `JobDataMap.GetLongValueFromString` | `GetLong` | [Jobs](jobs.md) |
| `JobDataMap.GetNullableGuidValue` | `TryGet<Guid>` | [Jobs](jobs.md) |
| `JobDataMap.GetTimeSpanValue` | `Get<TimeSpan>` | [Jobs](jobs.md) |
| `JobDataMap.GetTimeSpanValueFromString` | `Get<TimeSpan>` | [Jobs](jobs.md) |
| `JobDataMap.TryGetBooleanValue` | `TryGetBoolean` | [Jobs](jobs.md) |
| `JobDataMap.TryGetBooleanValueFromString` | `TryGetBoolean` | [Jobs](jobs.md) |
| `JobDataMap.TryGetCharFromString` | `TryGet<char>` | [Jobs](jobs.md) |
| `JobDataMap.TryGetDateTimeOffsetValue` | `TryGetDateTimeOffset` | [Jobs](jobs.md) |
| `JobDataMap.TryGetDateTimeOffsetValueFromString` | `TryGetDateTimeOffset` | [Jobs](jobs.md) |
| `JobDataMap.TryGetDateTimeValue` | `TryGet<DateTime>` | [Jobs](jobs.md) |
| `JobDataMap.TryGetDateTimeValueFromString` | `TryGet<DateTime>` | [Jobs](jobs.md) |
| `JobDataMap.TryGetDoubleValue` | `TryGetDouble` | [Jobs](jobs.md) |
| `JobDataMap.TryGetDoubleValueFromString` | `TryGetDouble` | [Jobs](jobs.md) |
| `JobDataMap.TryGetFloatValue` | `TryGetFloat` | [Jobs](jobs.md) |
| `JobDataMap.TryGetFloatValueFromString` | `TryGetFloat` | [Jobs](jobs.md) |
| `JobDataMap.TryGetGuidValue` | `TryGet<Guid>` | [Jobs](jobs.md) |
| `JobDataMap.TryGetGuidValueFromString` | `TryGet<Guid>` | [Jobs](jobs.md) |
| `JobDataMap.TryGetIntValue` | `TryGetInt` | [Jobs](jobs.md) |
| `JobDataMap.TryGetIntValueFromString` | `TryGetInt` | [Jobs](jobs.md) |
| `JobDataMap.TryGetLongValue` | `TryGetLong` | [Jobs](jobs.md) |
| `JobDataMap.TryGetLongValueFromString` | `TryGetLong` | [Jobs](jobs.md) |
| `JobDataMap.TryGetTimeSpanValue` | `TryGet<TimeSpan>` | [Jobs](jobs.md) |
| `JobDataMap.TryGetTimeSpanValueFromString` | `TryGet<TimeSpan>` | [Jobs](jobs.md) |
| `JobDetailImpl` | `JobBuilder.Create<TJob>()` | [Jobs](jobs.md) |
| `JobExecutionProcessException` | In `Quartz` | [Jobs](jobs.md) |
| `JobFactoryOptions.AllowDefaultConstructor` | None | [Jobs](jobs.md) |
| `JobFactoryOptions.CreateScope` | None: each run has a scope | [Jobs](jobs.md) |
| `JobHistoryPageDto` | `PagedResult<DashboardHistoryEntry>` | [HTTP API](http-api.md) |
| `JobHistoryQueryDto` | `DashboardHistoryQuery` | [HTTP API](http-api.md) |
| `JobInstantiationException` | In `Quartz` | [Jobs](jobs.md) |
| `JobInterruptMonitorPlugin` | `AddJobTimeout`, or `[JobTimeout]` | [Listeners](listeners.md) |
| `JobListenerSupport` | `IJobListener` | [Listeners](listeners.md) |
| `JobRunShell` | None: internal | [Jobs](jobs.md) |
| `JobStoreCMT` | `UsePersistentStore(store => store.UseAmbientTransactions())` | [Stores](job-stores.md) |
| `JobStoreSupport` | `DelegatingJobStore`, or your own `IJobStore` | [Stores](job-stores.md) |
| `JobStoreTX` | `UsePersistentStore` | [Stores](job-stores.md) |
| `JsonConfigurationExtensions.UseJsonSerializer` | `UseNewtonsoftJsonSerializer` | [Serialization](serialization.md) |
| `JsonObjectSerializer` | `NewtonsoftJsonObjectSerializer` | [Serialization](serialization.md) |
| `JsonSchedulingDataProcessorPlugin` | In `Quartz.Plugins.Json` | [Listeners](listeners.md) |
| `JsonSchedulingOptions` | `FileSchedulingOptions` | [Configuration](configuration.md) |
| `JsonSerializerOptions` | `NewtonsoftJsonSerializerRegistry` | [Serialization](serialization.md) |
| `KeyMatcher<T>` | In `Quartz` | [Listeners](listeners.md) |
| `KeyMatcher<T>.KeyEquals` | `Matchers.Key(key)` | [Listeners](listeners.md) |
| `Key<T>` | In `Quartz` |  |
| `LibLogException` | None | [Telemetry](telemetry.md) |
| `ListenerManagerImpl` | `IScheduler.ListenerManager` | [Listeners](listeners.md) |
| `LogContext` | `LogProvider.SetLogProvider` | [Telemetry](telemetry.md) |
| `Logger` | `ILogger` | [Telemetry](telemetry.md) |
| `LoggingJobHistoryPlugin` | In `Quartz.Plugins.History` | [Listeners](listeners.md) |
| `LoggingTriggerHistoryPlugin` | In `Quartz.Plugins.History` | [Listeners](listeners.md) |
| `LogLevel` | `Microsoft.Extensions.Logging.LogLevel` | [Telemetry](telemetry.md) |
| `LogProvider` | In `Quartz.Diagnostics` | [Telemetry](telemetry.md) |
| `LogProvider.IsDisabled` | A filter in your `ILoggerFactory` | [Telemetry](telemetry.md) |
| `LogProvider.SetCurrentLogProvider` | `LogProvider.SetLogProvider` | [Telemetry](telemetry.md) |
| `MicrosoftDependencyInjectionJobFactory` | In `Quartz.Impl` | [Jobs](jobs.md) |
| `MisfireInstruction` | `MisfireInstructionCode`, or the enum of the trigger type | [Schedules](schedules.md) |
| `MisfireInstruction.CalendarIntervalTrigger` | `CalendarIntervalTriggerMisfireInstruction` | [Schedules](schedules.md) |
| `MisfireInstruction.CronTrigger` | `CronTriggerMisfireInstruction` | [Schedules](schedules.md) |
| `MisfireInstruction.DailyTimeIntervalTrigger` | `DailyTimeIntervalTriggerMisfireInstruction` | [Schedules](schedules.md) |
| `MisfireInstruction.RecurrenceTrigger` | `RecurrenceTriggerMisfireInstruction` | [Schedules](schedules.md) |
| `MisfireInstruction.SimpleTrigger` | `SimpleTriggerMisfireInstruction` | [Schedules](schedules.md) |
| `MonthlyCalendar.SetDayExcluded` | `AddExcludedDay` or `RemoveExcludedDay` | [Schedules](schedules.md) |
| `NameMatcher<T>` | In `Quartz` | [Listeners](listeners.md) |
| `NameValueCollectionConverter` | None | [Serialization](serialization.md) |
| `NativeJob` | In `Quartz.Jobs` | [Jobs](jobs.md) |
| `NewtonsoftJsonSerializerOptions` | `NewtonsoftJsonSerializerRegistry` | [Serialization](serialization.md) |
| `NoOpJob` | In `Quartz.Jobs` | [Jobs](jobs.md) |
| `NotMatcher<T>` | In `Quartz` | [Listeners](listeners.md) |
| `NotMatcher<T>.Not` | `matcher.Not()` | [Listeners](listeners.md) |
| `ObjectExtensions` | None: internal | [Jobs](jobs.md) |
| `ObjectUtils` | None | [Jobs](jobs.md) |
| `OperationName` | In `Quartz.Diagnostics` | [Telemetry](telemetry.md) |
| `OrMatcher<T>` | In `Quartz` | [Listeners](listeners.md) |
| `OrMatcher<T>.Or` | `left.Or(right)` | [Listeners](listeners.md) |
| `PluginConfigurationExtensions.UseJobAutoInterrupt` | `AddJobTimeout` | [Listeners](listeners.md) |
| `PostgreSQLRowLockSemaphore` | `PostgreSqlSelectForUpdateLockHandler` | [Stores](job-stores.md) |
| `PropertiesHolder` | Typed options | [Configuration](configuration.md) |
| `PropertiesParser` | None: internal | [Configuration](configuration.md) |
| `PropertiesSetter` | Typed options | [Configuration](configuration.md) |
| `PropertySettingJobFactory` | In `Quartz.Impl` | [Jobs](jobs.md) |
| `PropertySettingJobFactory.InstantiateJob` | `CreateJobInstance` | [Jobs](jobs.md) |
| `PropertySettingJobFactory.ThrowIfPropertyNotFound` | `PropertyMismatchBehavior.Throw` | [Jobs](jobs.md) |
| `PropertySettingJobFactory.WarnIfPropertyNotFound` | `PropertyMismatchBehavior.Warn` | [Jobs](jobs.md) |
| `Quartz.AspNetCore` | Namespace `Quartz` |  |
| `Quartz.Core` | None: internal. `JobExecutionProcessException` is in `Quartz` |  |
| `Quartz.Impl.Matchers` | Namespace `Quartz` |  |
| `Quartz.Impl.Redis` | Namespace `Quartz.Extensions.Redis` | [Stores](job-stores.md) |
| `Quartz.Job` | Namespace `Quartz.Jobs` |  |
| `Quartz.Listener` | Namespace `Quartz.Listeners` |  |
| `Quartz.Logging` | Namespace `Quartz.Diagnostics` | [Telemetry](telemetry.md) |
| `Quartz.Plugin` | Namespace `Quartz.Plugins` |  |
| `Quartz.Serialization.Json.Triggers` | Namespace `Quartz.Serialization.Newtonsoft.Triggers` | [Serialization](serialization.md) |
| `Quartz.Simpl` | Namespace `Quartz.Impl` |  |
| `Quartz.Spi` | Namespace `Quartz.Extensibility` |  |
| `Quartz.Triggers` | Namespace `Quartz.Serialization.SystemTextJson.Triggers` | [Serialization](serialization.md) |
| `Quartz.Util` | None. `Key<T>` is in `Quartz` |  |
| `Quartz.Xml` | None. No public type is left in it |  |
| `QuartzConfigurationHelper` | `AddQuartz(configuration)` | [Configuration](configuration.md) |
| `QuartzConfiguratorExecutionLimitsExtensions` | `IQuartzBuilder.UseExecutionLimits` | [Configuration](configuration.md) |
| `QuartzDashboardOptions.ApiPath` | None | [HTTP API](http-api.md) |
| `QuartzDashboardOptions.AuthorizationFilter` | `AuthorizationPolicy` | [HTTP API](http-api.md) |
| `QuartzDiagnosticOptions` | `AddSource(QuartzInstrumentation.ActivitySourceName)` | [Telemetry](telemetry.md) |
| `QuartzEnvironment` | `System.Environment` | [Jobs](jobs.md) |
| `QuartzOptions.AddJob` | `AddQuartz(q => q.AddJob(…))` | [Configuration](configuration.md) |
| `QuartzOptions.AddTrigger` | `AddQuartz(q => q.AddTrigger(…))` | [Configuration](configuration.md) |
| `QuartzOptions.JobDetails` | `AddQuartz(q => q.AddJob(…))` | [Configuration](configuration.md) |
| `QuartzOptions.JobFactory` | `UseJobFactory<T>()` | [Configuration](configuration.md) |
| `QuartzOptions.MisfireThreshold` | `MisfireThreshold` of the store options | [Configuration](configuration.md) |
| `QuartzOptions.SchedulerId` | `QuartzSchedulerOptions.InstanceId` | [Configuration](configuration.md) |
| `QuartzOptions.SchedulerName` | `QuartzSchedulerOptions.InstanceName` | [Configuration](configuration.md) |
| `QuartzOptions.ToNameValueCollection` | `ToProperties` | [Configuration](configuration.md) |
| `QuartzOptions.Triggers` | `AddQuartz(q => q.AddTrigger(…))` | [Configuration](configuration.md) |
| `QuartzRandom` | `System.Random` | [Jobs](jobs.md) |
| `QuartzScheduler` | Resolve `IScheduler` | [Scheduler](scheduler.md) |
| `QuartzSchedulerResources` | `QuartzSchedulerOptions` | [Configuration](configuration.md) |
| `QuartzSchedulerThread` | None: internal | [Scheduler](scheduler.md) |
| `QuartzServiceCollectionExtensions.AddQuartzServer` | `AddQuartzHostedService` | [Configuration](configuration.md) |
| `RAMJobStore` | In `Quartz.Impl` | [Stores](job-stores.md) |
| `RecoverMisfiredJobsResult` | None: internal | [Stores](job-stores.md) |
| `RecurrenceScheduleBuilder.WithMisfireHandlingInstructionDoNothing` | `WithMisfireInstruction(RecurrenceTriggerMisfireInstruction.DoNothing)` | [Schedules](schedules.md) |
| `RecurrenceScheduleBuilder.WithMisfireHandlingInstructionFireAndProceed` | `WithMisfireInstruction(RecurrenceTriggerMisfireInstruction.FireAndProceed)` | [Schedules](schedules.md) |
| `RecurrenceScheduleBuilder.WithMisfireHandlingInstructionIgnoreMisfires` | `WithMisfireInstruction(RecurrenceTriggerMisfireInstruction.IgnoreMisfires)` | [Schedules](schedules.md) |
| `RecurrenceTriggerBuilderExtensions` | `TriggerConfiguratorExtensions` | [Schedules](schedules.md) |
| `RecurrenceTriggerSerializer` | In `Quartz.Serialization.Newtonsoft.Triggers` or `Quartz.Serialization.SystemTextJson.Triggers` | [Serialization](serialization.md) |
| `RedisSemaphore` | `RedisLockHandler` | [Stores](job-stores.md) |
| `RedisSemaphore.LockRetryIntervalMilliseconds` | `LockRetryInterval`, a `TimeSpan` | [Stores](job-stores.md) |
| `RedisSemaphore.LockTtlMilliseconds` | `LockTimeToLive`, a `TimeSpan` | [Stores](job-stores.md) |
| `RemoteScheduler` | The `Quartz.HttpClient` package | [Scheduler](scheduler.md) |
| `RemotingSchedulerProxyFactory` | The `Quartz.HttpClient` package | [Scheduler](scheduler.md) |
| `ScheduleBuilder<T>` | `IScheduleBuilder` | [Schedules](schedules.md) |
| `SchedulerBuilder` | `QuartzSchedulerBuilder` | [Configuration](configuration.md) |
| `SchedulerBuilder.AdoProviderOptions` | `DataSourceOptions` | [Configuration](configuration.md) |
| `SchedulerBuilder.BuildScheduler` | `QuartzSchedulerBuilder.BuildScheduler`, a `ValueTask` | [Configuration](configuration.md) |
| `SchedulerBuilder.ClusterOptions` | `ClusteringOptions` | [Configuration](configuration.md) |
| `SchedulerBuilder.InMemoryStoreOptions` | `InMemoryJobStoreOptions` | [Configuration](configuration.md) |
| `SchedulerBuilder.PersistentStoreOptions` | `IPersistentStoreBuilder` | [Configuration](configuration.md) |
| `SchedulerBuilder.PersistentStoreOptions.AcceptEnlistedTransactions` | `AdoJobStoreOptions.AcceptEnlistedTransactions` | [Configuration](configuration.md) |
| `SchedulerBuilder.PersistentStoreOptions.CommandTimeout` | `AdoJobStoreOptions.CommandTimeout` | [Configuration](configuration.md) |
| `SchedulerBuilder.PersistentStoreOptions.MaxTransientRetries` | `AdoJobStoreOptions.MaxTransientRetries` | [Configuration](configuration.md) |
| `SchedulerBuilder.PersistentStoreOptions.PerformSchemaValidation` | `AdoJobStoreOptions.SchemaProvisioning` | [Configuration](configuration.md) |
| `SchedulerBuilder.PersistentStoreOptions.RetryInterval` | `AdoJobStoreOptions.DbRetryInterval` | [Configuration](configuration.md) |
| `SchedulerBuilder.PersistentStoreOptions.UseProperties` | `AdoJobStoreOptions.StoreJobDataAsStrings` | [Configuration](configuration.md) |
| `SchedulerBuilder.ProxyToRemoteScheduler` | The `Quartz.HttpClient` package | [Configuration](configuration.md) |
| `SchedulerBuilder.StoreOptions` | `InMemoryJobStoreOptions` or `IPersistentStoreBuilder` | [Configuration](configuration.md) |
| `SchedulerBuilder.ThreadPoolOptions` | `Quartz.ThreadPoolOptions` | [Configuration](configuration.md) |
| `SchedulerBuilder.WithBatchTriggerAcquisitionFireAheadTimeWindow` | `QuartzSchedulerOptions.BatchTriggerAcquisitionFireAheadTimeWindow` | [Configuration](configuration.md) |
| `SchedulerBuilder.WithId` | `QuartzSchedulerOptions.InstanceId` | [Configuration](configuration.md) |
| `SchedulerBuilder.WithInterruptJobsOnShutdown` | `QuartzSchedulerOptions.ShutdownJobInterruption` | [Configuration](configuration.md) |
| `SchedulerBuilder.WithInterruptJobsOnShutdownWithWait` | `QuartzSchedulerOptions.ShutdownJobInterruption` | [Configuration](configuration.md) |
| `SchedulerBuilder.WithMaxBatchSize` | `QuartzSchedulerOptions.MaxBatchSize` | [Configuration](configuration.md) |
| `SchedulerBuilder.WithMisfireThreshold` | `MisfireThreshold` of the store options | [Configuration](configuration.md) |
| `SchedulerBuilder.WithName` | `QuartzSchedulerOptions.InstanceName` | [Configuration](configuration.md) |
| `SchedulerConstants.DefaultGroup` | `JobKey.DefaultGroup` or `TriggerKey.DefaultGroup` | [Scheduler](scheduler.md) |
| `SchedulerConstants.FailedJobOriginalTriggerFiretime` | `FailedJobOriginalTriggerFireTime` | [Scheduler](scheduler.md) |
| `SchedulerConstants.FailedJobOriginalTriggerScheduledFiretime` | `FailedJobOriginalTriggerScheduledFireTime` | [Scheduler](scheduler.md) |
| `SchedulerExtensions` | The same methods on `IScheduler` | [Scheduler](scheduler.md) |
| `SchedulerListenerSupport` | `ISchedulerListener` | [Listeners](listeners.md) |
| `SchedulerMetaData` | `SchedulerMetadata` | [Scheduler](scheduler.md) |
| `SchedulerMetaData.InStandbyMode` | `Status` | [Scheduler](scheduler.md) |
| `SchedulerMetaData.JobStoreSupportsPersistence` | `JobStorePersistent` | [Scheduler](scheduler.md) |
| `SchedulerMetaData.JobStoreType` | `JobStoreTypeName` | [Scheduler](scheduler.md) |
| `SchedulerMetaData.NumberOfJobsExecuted` | `JobsExecuted` | [Scheduler](scheduler.md) |
| `SchedulerMetaData.SchedulerRemote` | `IsProxy` | [Scheduler](scheduler.md) |
| `SchedulerMetaData.SchedulerType` | `SchedulerTypeName` | [Scheduler](scheduler.md) |
| `SchedulerMetaData.Shutdown` | `Status` | [Scheduler](scheduler.md) |
| `SchedulerMetaData.Started` | `Status` | [Scheduler](scheduler.md) |
| `SchedulerMetaData.ThreadPoolType` | `ThreadPoolTypeName` | [Scheduler](scheduler.md) |
| `SchedulerPluginConfigurationExtensions` | `IQuartzBuilder.AddPlugin<T>()` | [Listeners](listeners.md) |
| `SchedulerPluginConfigurationExtensions.UsePlugin` | `IQuartzBuilder.AddPlugin<T>()` | [Listeners](listeners.md) |
| `SchedulerRepository` | Resolve `ISchedulerRepository` | [Configuration](configuration.md) |
| `SchedulerSignalerImpl` | Take `ISchedulerSignaler` in your constructor | [Stores](job-stores.md) |
| `SchedulingOptions.OverWriteExistingData` | `OverwriteExistingData` | [Configuration](configuration.md) |
| `SendMailJob` | In `Quartz.Jobs` | [Jobs](jobs.md) |
| `SendMailJob.BuildMessageFromParameters` | `BuildMessage(SendMailOptions)` | [Jobs](jobs.md) |
| `SendMailJob.GetOptionalParameter` | `SendMailOptions.FromJobData` | [Jobs](jobs.md) |
| `SendMailJob.GetRequiredParameter` | `SendMailOptions.FromJobData` | [Jobs](jobs.md) |
| `SendMailJob.MailInfo` | `Quartz.Jobs.MailInfo` | [Jobs](jobs.md) |
| `SendMailJob.MailInfo.SmtpPassword` | `MailInfo.Credentials` | [Jobs](jobs.md) |
| `SendMailJob.MailInfo.SmtpUserName` | `MailInfo.Credentials` | [Jobs](jobs.md) |
| `ServiceCollectionExtensions` | `QuartzServiceCollectionExtensions` and `QuartzBuilderExtensions` | [Configuration](configuration.md) |
| `ServiceCollectionExtensions.AddDataSourceProvider` | `DataSourceOptions.UseRegisteredDataSource` | [Configuration](configuration.md) |
| `ShutdownHookPlugin` | `AddQuartzHostedService` | [Listeners](listeners.md) |
| `SimpleInstanceIdGenerator` | None: it is the default | [Configuration](configuration.md) |
| `SimpleJobFactory` | In `Quartz.Impl` | [Jobs](jobs.md) |
| `SimplePropertiesTriggerPersistenceDelegateSupport` | `SimplePropertiesTriggerPersistenceDelegateBase` | [Stores](job-stores.md) |
| `SimpleScheduleBuilder.RepeatHourlyForever` | `WithInterval(TimeSpan.FromHours(n)).RepeatForever()` | [Schedules](schedules.md) |
| `SimpleScheduleBuilder.RepeatHourlyForTotalCount` | `WithInterval(TimeSpan.FromHours(n)).WithRepeatCount(count - 1)` | [Schedules](schedules.md) |
| `SimpleScheduleBuilder.RepeatMinutelyForever` | `WithInterval(TimeSpan.FromMinutes(n)).RepeatForever()` | [Schedules](schedules.md) |
| `SimpleScheduleBuilder.RepeatMinutelyForTotalCount` | `WithInterval(TimeSpan.FromMinutes(n)).WithRepeatCount(count - 1)` | [Schedules](schedules.md) |
| `SimpleScheduleBuilder.RepeatSecondlyForever` | `WithInterval(TimeSpan.FromSeconds(n)).RepeatForever()` | [Schedules](schedules.md) |
| `SimpleScheduleBuilder.RepeatSecondlyForTotalCount` | `WithInterval(TimeSpan.FromSeconds(n)).WithRepeatCount(count - 1)` | [Schedules](schedules.md) |
| `SimpleScheduleBuilder.WithIntervalInHours` | `WithInterval(TimeSpan.FromHours(n))` | [Schedules](schedules.md) |
| `SimpleScheduleBuilder.WithIntervalInMinutes` | `WithInterval(TimeSpan.FromMinutes(n))` | [Schedules](schedules.md) |
| `SimpleScheduleBuilder.WithIntervalInSeconds` | `WithInterval(TimeSpan.FromSeconds(n))` | [Schedules](schedules.md) |
| `SimpleScheduleBuilder.WithMisfireHandlingInstructionFireNow` | `WithMisfireInstruction(SimpleTriggerMisfireInstruction.FireNow)` | [Schedules](schedules.md) |
| `SimpleScheduleBuilder.WithMisfireHandlingInstructionIgnoreMisfires` | `WithMisfireInstruction(SimpleTriggerMisfireInstruction.IgnoreMisfires)` | [Schedules](schedules.md) |
| `SimpleScheduleBuilder.WithMisfireHandlingInstructionNextWithExistingCount` | `WithMisfireInstruction(SimpleTriggerMisfireInstruction.NextWithExistingCount)` | [Schedules](schedules.md) |
| `SimpleScheduleBuilder.WithMisfireHandlingInstructionNextWithRemainingCount` | `WithMisfireInstruction(SimpleTriggerMisfireInstruction.NextWithRemainingCount)` | [Schedules](schedules.md) |
| `SimpleScheduleBuilder.WithMisfireHandlingInstructionNowWithExistingCount` | `WithMisfireInstruction(SimpleTriggerMisfireInstruction.NowWithExistingCount)` | [Schedules](schedules.md) |
| `SimpleScheduleBuilder.WithMisfireHandlingInstructionNowWithRemainingCount` | `WithMisfireInstruction(SimpleTriggerMisfireInstruction.NowWithRemainingCount)` | [Schedules](schedules.md) |
| `SimpleScheduleTriggerBuilderExtensions` | `TriggerConfiguratorExtensions` | [Schedules](schedules.md) |
| `SimpleSemaphore` | None: internal. It is the default without clustering | [Stores](job-stores.md) |
| `SimpleTriggerImpl.ComputeNumTimesFiredBetween` | `ComputeNumberOfTimesFiredBetween` | [Schedules](schedules.md) |
| `SimpleTriggerSerializer` | In `Quartz.Serialization.Newtonsoft.Triggers` or `Quartz.Serialization.SystemTextJson.Triggers` | [Serialization](serialization.md) |
| `SimpleTypeLoadHelper` | `UseSimpleTypeLoader`, or your own `ITypeLoader` | [Stores](job-stores.md) |
| `StdAdoConstants` | `AdoConstants` | [Stores](job-stores.md) |
| `StdAdoDelegate.GetSelectNextMisfiredTriggersInStateToAcquireSql` | `GetSelectMisfiredTriggersToRecoverSql` | [Stores](job-stores.md) |
| `StdAdoDelegate.GetSelectNextTriggerToAcquireWithExecutionGroupSql` | `GetSelectNextTriggerToAcquireSql` | [Stores](job-stores.md) |
| `StdAdoDelegate.GetSelectNextTriggerToAcquireWithPreferredNodeOnlySql` | `GetSelectNextTriggerToAcquireSql` | [Stores](job-stores.md) |
| `StdAdoDelegate.GetSelectNextTriggerToAcquireWithPreferredNodeSql` | `GetSelectNextTriggerToAcquireSql` | [Stores](job-stores.md) |
| `StdAdoDelegate.GetStorableJobTypeName` | `new JobType(type).FullName` | [Stores](job-stores.md) |
| `StdAdoDelegate.IsTriggerCurrentlyExecuting(conn, name, group)` | The same, with a `TriggerKey` | [Stores](job-stores.md) |
| `StdAdoDelegate.SchedulerNameLiteral` | None: the name is a SQL parameter | [Stores](job-stores.md) |
| `StdAdoDelegate.SupportsExecutionGroupColumn` | None: the column is required | [Stores](job-stores.md) |
| `StdAdoDelegate.SupportsMisfireOriginalFireTimeColumn` | None: the column is required | [Stores](job-stores.md) |
| `StdAdoDelegate.SupportsPreferredNodeColumn` | None: the column is required | [Stores](job-stores.md) |
| `StdJobRunShellFactory` | None: internal | [Configuration](configuration.md) |
| `StdRowLockSemaphore` | `SelectForUpdateLockHandler` | [Stores](job-stores.md) |
| `StdScheduler` | Resolve `IScheduler` | [Scheduler](scheduler.md) |
| `StdSchedulerFactory` | `QuartzSchedulerBuilder.Create().UseProperties(properties)` | [Configuration](configuration.md) |
| `StdSchedulerFactory.AutoGenerateInstanceId` | `QuartzSchedulerOptions.GenerateInstanceId` | [Configuration](configuration.md) |
| `StdSchedulerFactory.ConfigurationSectionName` | None: use `IConfiguration` | [Configuration](configuration.md) |
| `StdSchedulerFactory.DefaultInstanceId` | `QuartzSchedulerOptions.DefaultInstanceId` | [Configuration](configuration.md) |
| `StdSchedulerFactory.GetDBConnectionManager` | Resolve `IDbProvider` | [Configuration](configuration.md) |
| `StdSchedulerFactory.GetDefaultScheduler` | Inject `IScheduler`, or keep the one you built | [Configuration](configuration.md) |
| `StdSchedulerFactory.GetNamedConnectionString` | `DataSourceOptions.ConnectionStringName` | [Configuration](configuration.md) |
| `StdSchedulerFactory.GetSchedulerRepository` | Resolve `ISchedulerRepository` | [Configuration](configuration.md) |
| `StdSchedulerFactory.Initialize` | `QuartzSchedulerBuilder.UseProperties` | [Configuration](configuration.md) |
| `StdSchedulerFactory.Instantiate` | None | [Configuration](configuration.md) |
| `StdSchedulerFactory.InstantiateType` | Register the type in the container | [Configuration](configuration.md) |
| `StdSchedulerFactory.IsSupportedConfigurationKey` | The key `quartz.checkConfiguration` | [Configuration](configuration.md) |
| `StdSchedulerFactory.LoadType` | `ITypeLoader` | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertiesFile` | None: the file is not read | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertyCheckConfiguration` | Key `quartz.checkConfiguration` | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertyDataSourceConnectionString` | `DataSourceOptions.ConnectionString` | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertyDataSourceConnectionStringName` | `DataSourceOptions.ConnectionStringName` | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertyDataSourcePrefix` | `DataSourceOptions` | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertyDataSourceProvider` | `DataSourceOptions.Provider` | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertyDbProvider` | The metadata argument of `UseGenericDatabase` | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertyDbProviderType` | `UseConnectionProvider<T>()` | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertyExecutionLimitPrefix` | `UseExecutionLimits` | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertyJobListenerPrefix` | `AddJobListener<T>()` | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertyJobStoreDbRetryInterval` | `AdoJobStoreOptions.DbRetryInterval` | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertyJobStoreLockHandlerPrefix` | `UseLockHandler<T>()` | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertyJobStoreLockHandlerType` | `UseLockHandler<T>()` | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertyJobStorePrefix` | `AdoJobStoreOptions` or `InMemoryJobStoreOptions` | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertyJobStoreType` | `UseInMemoryStore`, `UsePersistentStore` or `UseJobStore` | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertyListenerType` | `AddJobListener<T>()` or `AddTriggerListener<T>()` | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertyObjectSerializer` | `UseSerializer<T>()` | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertyPluginPrefix` | `AddPlugin<T>()` | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertyPluginType` | `AddPlugin<T>()` | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertySchedulerBatchTimeWindow` | `QuartzSchedulerOptions.BatchTriggerAcquisitionFireAheadTimeWindow` | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertySchedulerContextPrefix` | `QuartzSchedulerOptions.Context` | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertySchedulerExporterPrefix` | None | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertySchedulerExporterType` | None | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertySchedulerIdleWaitTime` | `QuartzSchedulerOptions.IdleWaitTime` | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertySchedulerInstanceId` | `QuartzSchedulerOptions.InstanceId` | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertySchedulerInstanceIdGeneratorPrefix` | `UseInstanceIdGenerator<T>()` | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertySchedulerInstanceIdGeneratorType` | `UseInstanceIdGenerator<T>()` | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertySchedulerInstanceName` | `QuartzSchedulerOptions.InstanceName` | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertySchedulerInterruptJobsOnShutdown` | `QuartzSchedulerOptions.ShutdownJobInterruption` | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertySchedulerInterruptJobsOnShutdownWithWait` | `QuartzSchedulerOptions.ShutdownJobInterruption` | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertySchedulerJobFactoryPrefix` | `UseJobFactory<T>()` | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertySchedulerJobFactoryType` | `UseJobFactory<T>()` | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertySchedulerMakeSchedulerThreadDaemon` | None | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertySchedulerMaxBatchSize` | `QuartzSchedulerOptions.MaxBatchSize` | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertySchedulerName` | None | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertySchedulerProxy` | The `Quartz.HttpClient` package | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertySchedulerProxyType` | The `Quartz.HttpClient` package | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertySchedulerThreadName` | None | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertySchedulerTypeLoadHelperType` | `UseTypeLoader<T>()` | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertyTablePrefix` | `AdoJobStoreOptions.TablePrefix` | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertyThreadExecutor` | None | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertyThreadExecutorType` | None | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertyThreadPoolPrefix` | `ThreadPoolOptions` | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertyThreadPoolType` | `UseThreadPool<T>()` | [Configuration](configuration.md) |
| `StdSchedulerFactory.PropertyTriggerListenerPrefix` | `AddTriggerListener<T>()` | [Configuration](configuration.md) |
| `StdSchedulerFactory.SystemPropertyAsInstanceId` | The value `SYS_PROP` | [Configuration](configuration.md) |
| `StdSchedulerFactory.ValidateConfiguration` | The key `quartz.checkConfiguration` | [Configuration](configuration.md) |
| `StringExtensions` | None: internal | [Jobs](jobs.md) |
| `StringKeyDirtyFlagMap` | `JobDataMap` or `SchedulerContext` | [Jobs](jobs.md) |
| `StringKeyDirtyFlagMap.GetChar` | `Get<char>` | [Jobs](jobs.md) |
| `StringKeyDirtyFlagMap.GetDateTime` | `Get<DateTime>` | [Jobs](jobs.md) |
| `StringKeyDirtyFlagMap.GetGuid` | `Get<Guid>` | [Jobs](jobs.md) |
| `StringKeyDirtyFlagMap.GetKeys` | `Keys` | [Jobs](jobs.md) |
| `StringKeyDirtyFlagMap.GetNullableGuid` | `TryGet<Guid>` | [Jobs](jobs.md) |
| `StringKeyDirtyFlagMap.GetTimeSpan` | `Get<TimeSpan>` | [Jobs](jobs.md) |
| `StringKeyDirtyFlagMap.TryGetChar` | `TryGet<char>` | [Jobs](jobs.md) |
| `StringKeyDirtyFlagMap.TryGetDateTime` | `TryGet<DateTime>` | [Jobs](jobs.md) |
| `StringKeyDirtyFlagMap.TryGetGuid` | `TryGet<Guid>` | [Jobs](jobs.md) |
| `StringKeyDirtyFlagMap.TryGetNullableGuid` | `TryGet<Guid>` | [Jobs](jobs.md) |
| `StringKeyDirtyFlagMap.TryGetTimeSpan` | `TryGet<TimeSpan>` | [Jobs](jobs.md) |
| `StringMatcher<T>` | In `Quartz` | [Listeners](listeners.md) |
| `StringOperator` | In `Quartz` | [Listeners](listeners.md) |
| `StructuredLoggingJobHistoryPlugin` | In `Quartz.Plugins.History` | [Listeners](listeners.md) |
| `StructuredLoggingTriggerHistoryPlugin` | In `Quartz.Plugins.History` | [Listeners](listeners.md) |
| `SystemPropertyInstanceIdGenerator` | The value `SYS_PROP` of `quartz.scheduler.instanceId` | [Configuration](configuration.md) |
| `SystemTextJsonObjectSerializer` | In `Quartz.Impl` | [Serialization](serialization.md) |
| `SystemTextJsonObjectSerializer.AddCalendarSerializer` | `SystemTextJsonSerializerRegistry` | [Serialization](serialization.md) |
| `SystemTextJsonObjectSerializer.AddTriggerSerializer` | `SystemTextJsonSerializerRegistry` | [Serialization](serialization.md) |
| `SystemTextJsonSerializerOptions` | `SystemTextJsonSerializerRegistry` | [Serialization](serialization.md) |
| `SystemTime` | `TimeProvider` | [Schedules](schedules.md) |
| `TaskSchedulingThreadPool` | In `Quartz.Impl` | [Stores](job-stores.md) |
| `TaskSchedulingThreadPool.DefaultMaxConcurrency` | `ThreadPoolOptions.DefaultMaxConcurrency` | [Stores](job-stores.md) |
| `TaskSchedulingThreadPool.ThreadCount` | `MaxConcurrency` | [Stores](job-stores.md) |
| `TaskSchedulingThreadPool.ThreadPriority` | None | [Stores](job-stores.md) |
| `TimeOfDay` | `TimeOnly` | [Schedules](schedules.md) |
| `TimeOfDay.Before` | The `<` operator | [Schedules](schedules.md) |
| `TimeOfDay.HourAndMinuteOfDay` | `new TimeOnly(h, m)` | [Schedules](schedules.md) |
| `TimeOfDay.HourMinuteAndSecondOfDay` | `new TimeOnly(h, m, s)` | [Schedules](schedules.md) |
| `TimeZoneConverterPlugin` | `UseTimeZoneConverter()` | [Listeners](listeners.md) |
| `TimeZoneUtil` | `TimeZones` | [Schedules](schedules.md) |
| `TimeZoneUtil.ConvertTime` | `TimeZoneInfo.ConvertTime` | [Schedules](schedules.md) |
| `TimeZoneUtil.CustomResolver` | `TimeZones.AddResolver` | [Schedules](schedules.md) |
| `TimeZoneUtil.FindTimeZoneById` | `TimeZones.FindById` | [Schedules](schedules.md) |
| `TimeZoneUtil.GetUtcOffset` | `TimeZones.GetUtcOffset` | [Schedules](schedules.md) |
| `TriggerAcquireResult.JobType` | `JobTypeName` | [Stores](job-stores.md) |
| `TriggerAcquireResult.TriggerGroup` | `TriggerKey.Group` | [Stores](job-stores.md) |
| `TriggerAcquireResult.TriggerName` | `TriggerKey.Name` | [Stores](job-stores.md) |
| `TriggerDetailDto` | `ITrigger` | [HTTP API](http-api.md) |
| `TriggerExtensions` | `TriggerConfiguratorExtensions` | [Schedules](schedules.md) |
| `TriggerFiredBundle` | In `Quartz.Extensibility`. An object initializer replaces the constructor | [Stores](job-stores.md) |
| `TriggerFiredBundle.PrevFireTimeUtc` | `PreviousFireTimeUtc` | [Stores](job-stores.md) |
| `TriggerFiredResult` | In `Quartz.Extensibility` | [Stores](job-stores.md) |
| `TriggerListenerSupport` | `ITriggerListener` | [Listeners](listeners.md) |
| `TriggerSerializer<T>` | In `Quartz.Serialization.Newtonsoft.Triggers` or `Quartz.Serialization.SystemTextJson.Triggers` | [Serialization](serialization.md) |
| `TriggerStatus` | `StoredTriggerHeader` | [Stores](job-stores.md) |
| `TriggerTimeComparator` | None: internal | [Schedules](schedules.md) |
| `TriggerUtils` | `TriggerFireTimes` | [Schedules](schedules.md) |
| `TriggerUtils.ComputeEndTimeToAllowParticularNumberOfFirings` | `TriggerFireTimes.ComputeEndTimeForCount` | [Schedules](schedules.md) |
| `TriggerUtils.ComputeFireTimes` | `TriggerFireTimes.Compute` | [Schedules](schedules.md) |
| `TriggerUtils.ComputeFireTimesBetween` | `TriggerFireTimes.ComputeBetween` | [Schedules](schedules.md) |
| `TriggerWrapper` | None: internal | [Stores](job-stores.md) |
| `UnableToInterruptJobException` | None: nothing throws it | [Scheduler](scheduler.md) |
| `UpdateLockRowSemaphore` | `UpdateRowLockHandler` | [Stores](job-stores.md) |
| `UpdateLockRowSemaphoreMOT` | `SqlServerMemoryOptimizedUpdateRowLockHandler` | [Stores](job-stores.md) |
| `ValidationException` | `SchedulingDataValidationException` | [Scheduler](scheduler.md) |
| `WeeklyCalendar.SetDayExcluded` | `AddExcludedDay` or `RemoveExcludedDay` | [Schedules](schedules.md) |
| `XMLSchedulingDataProcessor` | `UseXmlSchedulingConfiguration` | [Configuration](configuration.md) |
| `XMLSchedulingDataProcessorPlugin` | `XmlSchedulingDataProcessorPlugin` | [Listeners](listeners.md) |
| `XMLSchedulingDataProcessorPlugin.JobFile` | None: internal | [Listeners](listeners.md) |
| `XMLSchedulingDataProcessorPlugin.ProcessFile` | `FileUpdated` | [Listeners](listeners.md) |
| `XmlSchedulingOptions` | `FileSchedulingOptions` | [Configuration](configuration.md) |
| `ZeroSizeThreadPool` | In `Quartz.Impl` | [Stores](job-stores.md) |
| `ZeroSizeThreadPool.AvailableThreadCount` | `PoolSize` | [Stores](job-stores.md) |

## Sealed classes {#sealed}

You could derive from these on 3.x. Now the compiler reports `CS0509`, or `CS0506` for a member that is not virtual any more:

| Sealed in 4.x | Do this |
|---|---|
| The calendars, such as `HolidayCalendar` | Derive from `BaseCalendar`, or implement `ICalendar` |
| `DefaultThreadPool`, `ZeroSizeThreadPool` | Derive from `TaskSchedulingThreadPool`, or implement `IThreadPool` |
| `RAMJobStore` | Derive from [`DelegatingJobStore`](job-stores.md#subclasses-of-a-shipped-store) |
| `LoggingJobHistoryPlugin`, `LoggingTriggerHistoryPlugin`, the XML plugin | Implement `ISchedulerPlugin`. To change where the history goes, pass an `ILogger` |
| `JobChainingJobListener` | Implement `IJobListener` and forward to one |
| `JobExecutionContextImpl` | Implement `IJobExecutionContext` |
| The trigger persistence delegates | Derive from `SimplePropertiesTriggerPersistenceDelegateBase` |
| `JobExecutionException`, `ObjectAlreadyExistsException`, `LockException` and other exceptions | Throw your own exception around it |
| Builders, matchers, `JobDataMap`, `CronExpression` | Write an extension method |

The trigger classes, such as `CronTriggerImpl`, are still open.

## Names that collide {#collisions}

These types are new in the namespace `Quartz`. If another library or your own code has the same name, the compiler reports `CS0104`:

| Name | Also in |
|---|---|
| `RetryPolicy` | Polly and other resilience libraries |
| `JsonSerializationException` | Newtonsoft.Json |
| `QuartzSchedulerOptions` | MassTransit |
| `TimeRange`, `MonthDay`, `PagedResult<T>`, `PagedQuery`, `ThreadPoolOptions`, `DataSourceOptions`, `JobType`, `SchedulerStatus` | Often your own code |

Say which one you mean at the top of the file: `using RetryPolicy = Polly.Retry.RetryPolicy;`.

## Parameter names {#parameters}

Short parameter names were spelled out. This matters only for named arguments (`CS1739`): `cal` is `calendar`, `calName` is `calendarName`, `schedName` is `schedulerName`, `tz` and `timezone` are `timeZone`.

## Old names in settings and data {#old-names}

A 3.x type name in a `….type` key or in the column `JOB_CLASS_NAME` still works, such as `Quartz.Job.SendMailJob, Quartz.Jobs`. Quartz logs a warning until you write the new name there. This covers the renamed namespaces, stores, lock handlers and plugins of Quartz. For your own classes, declare [an alias](../jobs/rename.md).

## Next

- [Upgrade from 3.x](index.md)
- [Behavior that changes silently](behavior.md)
