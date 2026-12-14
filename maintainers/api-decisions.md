# Public API decisions

What was settled, frozen, kept and promised about the public API. Read the reason before reopening
any of it; most reasons are also on the member's XML docs.

`AGENTS.md` states each rule here in brief and routes to this document, which holds the full text
and wins where the two differ.

## `ValueTask`, and its one exception

- **All public APIs return `ValueTask`** rather than `Task` (e.g., `IJob.Execute`, `IScheduler` methods). This
  holds for classes too. The single exception is `Quartz.Dashboard.Hubs.IQuartzDashboardHubClient`, whose shape
  SignalR dictates: its typed-client proxy only implements `Task`-returning members, and it is emitted into a
  dynamic assembly, so the interface and its DTOs cannot be internal either — a strong-named assembly can only
  grant `InternalsVisibleTo` to a friend it names by public key. `QuartzDashboardHubClientProxyTest` is the guard.

## Naming decisions that are settled

These spots look inconsistent on purpose. Each was examined and ratified in the 4.0 API-finalization
pass; do not "finish" any of them.

- **The scheduler's noun is `JobDetail`; the store's noun is `Job`.** `IScheduler` hands users
  `IJobDetail`, so it says `GetJobDetail`/`GetJobDetails`; `IJobStore` speaks in storage terms, so it
  says `GetJob`/`GetJobs` beside `GetTrigger`/`GetTriggers`. Each interface is consistent *within*
  itself, and aligning one with the other would break the pairs on whichever side got "fixed".
- **`StdAdoDelegate` and the `*Delegate` dialect family keep their names.** The vocabulary is Quartz's
  cross-ecosystem identity: Java parity, `quartz.jobStore.driverDelegateType` spelled in countless
  configuration files, `database/README.md`, and the dialect docs all teach against
  `IDriverDelegate`/`SqlServerDelegate`/`PostgreSQLDelegate`/…. The `Std` prefix was retired everywhere
  else; `StdAdoDelegate` is the sole deliberate survivor.
- **`RAMJobStore` keeps its name**, for the reason `StdAdoDelegate` does: `quartz.jobStore.type` names
  the type, and twenty years of configuration files and tutorials spell it. Its options type is
  `InMemoryJobStoreOptions` and the builder method is `UseInMemoryStore`, because *those* are new names
  with no history to keep faith with — the mismatch is deliberate, not an unfinished rename.
- **The `*Utc` suffix on `DateTimeOffset` members stays.** `StartTimeUtc`, `EndTimeUtc`,
  `NextFireTimeUtc` and the rest carry an offset, which makes the suffix redundant on its face; it is
  Java parity, it is what every Quartz tutorial teaches, and it is twelve members against roughly 1,400
  call sites in this repository alone.
- **`Use*` is the verb for an extension that registers a plugin** — `UseStructuredJobLogging`,
  `UseJobHistoryLogging`, `UseXmlSchedulingConfiguration` — because a plugin is middleware over a
  scheduler's lifecycle and that is how middleware reads. `AddPlugin<T>` is the generic form, for a
  plugin with no extension of its own. `Add*` stays for things a scheduler *contains*: jobs, triggers,
  calendars, listeners. `UseTimeZoneConverter` keeps the verb although it registers no plugin, because
  what it installs is still a scheduler-wide capability.
- **Four history-logging plugins ship, not two.** `LoggingJobHistoryPlugin` /
  `LoggingTriggerHistoryPlugin` log through numbered format strings and
  `StructuredLoggingJobHistoryPlugin` / `StructuredLoggingTriggerHistoryPlugin` log the same events
  through named templates. The structured pair is the better default and is documented as such; the
  classic pair stays because a message template is a contract to whatever parses a deployment's logs,
  so retiring it is a break with no migration to offer. The plugin sweep of #3593 retired the plugins
  whose job the host already does — these are not those.
- **The `AddQuartz(NameValueCollection, …)` overloads stay beside their dictionary twins.** They are the
  3.x on-ramp, because a `NameValueCollection` is what an application migrating from
  `StdSchedulerFactory` already holds.
- **Reading has two altitudes, and both stay.** `IScheduler`'s `Query*` members take a query record —
  filter, page, optional total — and answer with headers; `SchedulerQueryExtensions`' `Get*` conveniences
  take none of that and answer with bare keys and names. The pause/resume matcher members are `*Groups`
  because the group set is what they write and answer with, which no list of keys can say.
- **`ISchedulerRepository` and `ISchedulerRegistry` answer different questions.** The repository is the
  live-instance directory — bind, remove, look up; the registry lists what a container has *registered*,
  built or not. Both stay.
- **`NameMatcher` — the arity-free one — sits outside `IMatcher<T>` on purpose.** That interface and the
  `Matchers.And`/`Or`/`Not` combinators are constrained to `Key<T>`, and a calendar's or a group's name
  is not a key.

## Overload sets audited and frozen in #3598

Counted, argued and left as they are. The reason each is not a set to thin is on the members
themselves, so read the XML docs before reopening one.

- **Job-store selection keeps all seven members**, because each says something the others cannot:
  the two shipped stores (`UseInMemoryStore`, `UsePersistentStore`), a persistent store of another type
  (`UsePersistentStore<T>`), a store of your own built by the container (`UseJobStore<T>`, plus
  `<T, TOptions>` for one with named options, which `custom-job-store.md` teaches), one you built
  (`UseJobStore(IJobStore)`), and one a factory builds over the scheduler's own parts
  (`UseJobStore(Func<…>)`).
- **Hosted-service registration keeps all six**: three shapes — the ordinary one, `<T>` for a subclass,
  and `(schedulerName, …)` for one scheduler's settings — on each of the two receivers. C# has no
  default type argument, so the first shape is not the second one written shorter.
- **`IThreadPool` keeps all six members**; each has exactly one caller in the scheduler, and
  `ZeroSizeThreadPool` stays public because `UseThreadPool<ZeroSizeThreadPool>()` needs it reachable.
- **`JobBuilder`/`TriggerBuilder` keep their companion classes while the schedule builders carry their
  own `Create`.** Generic inference forces it — `JobBuilder<MyJob>.Create()` would name the job type
  twice — and no schedule builder is generic.
- **`IScheduleBuilder.Build()` keeps returning `IMutableTrigger`,** and `ConfigureJobScope` keeps taking
  `TriggerFiredBundle`. Each is the only type that says the thing: the trigger builder must write onto
  what it is handed, and a firing before its job exists has no `IJobExecutionContext` yet.

## Examined in the alpha.5 audit and kept (#3603)

The rule above, for the things that are not names. The reason is on the member too.

- **The two day fields follow Vixie, not Cronos.** A field written exactly `*` or `?` restricts nothing
  and defers to the other; when both name days the expression fires on their *union*, so
  `0 0 0 13 * FRI` is every Friday **and** the 13th, where Cronos ANDs them and would fire only on
  Friday the 13th. The union is `crontab(5)`'s rule and what `cron-expressions.md` has always taught,
  and `UnixCronFormatTest` pins it. `*/n` is restricted here, unlike Vixie, whose parser reads the
  leading `*` first.
- **`CronFormat` is stated, never sniffed.** A five-field string throws in the default `Quartz` format,
  and the message names `CronFormat.Unix` and the rewritten expression. Auto-detect was rejected because
  the same digit is a different day in each dialect and a dropped middle field would change a schedule
  in silence; it can be added later, removing it could not.
- **Wrapping ranges and `H` are Quartz supersets over standard cron, and are identity.** A range whose
  end is below its start wraps instead of sorting its endpoints — `22-2` is five hours — and `H` spreads
  a firing deterministically from the trigger key or an explicit one.
  `CronExpressionWrappingRangeTest` pins the wrap, and the Unix rewrite carries both into five fields.
- **Every `ISchedulerListener` member leads with `IScheduler`.** No scheduler-listener notification has
  an execution context to reach its scheduler through, so the scheduler is the first argument instead —
  which is also what lets one instance serve several schedulers. `ITriggerListener` leads with the
  trigger, for the mirror reason.
- **`SchedulerContext` and `JobDataMap` are not twins to align.** The map is persisted, dirty-tracked
  and equatable, and its `PutAsString` writers are instance members because they take part in that
  change tracking; the context is never persisted and has nothing to track. Only the typed *read*
  accessors are shared, in `DataMapExtensions`.
- **`LogProvider.SetLogProvider` is the one static escape hatch, kept knowingly.** Plenty of things that
  log are never handed a logger by a container: a listener you constructed, a trigger deserialized out of
  a job store, the static helpers, a standalone `QuartzSchedulerBuilder`. Nor is it seeded from the
  container, whose `ILoggerFactory` a rebuilt host would leave disposed behind it.
- **The built-in trigger serializers are public and unsealed, and so are all five `*TriggerImpl` types.**
  That pairing is the subclassed-trigger seam: derive from the trigger, derive from its serializer, call
  `base.SerializeFields`/`base.DeserializeFields`. `BuiltInTriggerSerializerDerivationTest` fails if
  either half closes.
- **A job's timeout is `[JobTimeout]`, not a builder member.** How long the work may take is a property
  of the code that does it, and an attribute travels with the type through every job store, wire format
  and way of scheduling, as with `[DisallowConcurrentExecution]`. Nothing enforces it until
  `AddJobTimeout` registers the middleware. 4.10 adds a budget given as data beside it: see
  [A job timeout given as data](#a-job-timeout-given-as-data-4560).

## Promises 4.0 makes (#3647)

Extension policy, not taste. `how-tos/extending-quartz.md` is the reader-facing form.

- **A 4.0.x patch is additive.** Its baseline diff is additions only, and the database schema is frozen
  for the whole 4.0 line: a fix needing a new column waits for 4.1, one needing a changed public
  signature waits for 5.0.

- **A collaborator is handed a context object** — parameterless ctor, `init` properties — never a
  parameter list: `DriverDelegateContext`, `LockHandlerContext`, `TriggerFiredBundle` and the rest. A
  new datum is a non-`required` property, so it is source- and binary-compatible.
- **A member added to a public interface lands as a default interface member**, as on `IJobStore`,
  `IScheduler`, `ILockHandler` and `ITriggerPersistenceDelegate`; that is what makes freezing `IQuartzApiClient` and `ITriggerSerializer` without default bodies safe, and the baselines
  mark DIMs so the promise is checkable. A forwarder must *declare* every such member — an omitted one
  runs the default on the forwarder; `DelegatingForwardingTest` sweeps both delegating types for it.
- **Read-replica routing, if ever, is a DIM `IDbProvider.CreateReadConnection()`** — never a `readOnly`
  parameter on `CreateConnection`, which would break both public `IDbProvider` implementations.
- **`MON/2` is 4.1's `2/2`**, and `MON-FRI/2` is `2-6/2`: a textual day-of-week takes a step, in lockstep
  with the numeric form. 4.0 refused it because 3.x read it as a fortnight; that silent change of meaning
  is a documented hazard, not a reason to reopen this.

## A firing's occurrence (#4246)

`context.GetOccurrence()` names the occurrence a firing serves and why it runs, for a consumer that
deduplicates per occurrence. Decided in 4.8:

- **An extension returning a struct, not interface members.** On `IJobExecutionContext` it would be a
  default interface member that every hand-written context, test double and adapter inherits, and it adds
  nothing a context lacks: it reads the trigger's data, `ScheduledFireTimeUtc`, `RetryAttempt` and
  `Recovering`, as `GetBackfillSlot` and `GetInput` read theirs. A `readonly record struct`, because the
  answer is a value: compared, used as a key, never `null`, and grown by `init` properties.
- **The names.** An occurrence is one of the fire times a schedule calls for, as `RetryAttempt`'s docs
  already say; `FiringOccurrence` is the one a firing serves, and `FiringOrigin` why the firing runs.
  `GetOccurrence` sits beside `GetBackfillSlot` and `GetInput`. `FiringOrigin` has no `None`: every firing
  has an origin, so `Schedule` is `0`.
- **Backfill wins over manual.** A backfill copies its trigger's data, so a backfill of a stored `TriggerJob`
  trigger carries both marks. It stands in for the slot.
- **No misfire flag.** It would need the store's internal misfire marker on the context. A catch-up is
  `Schedule` with the missed time as its occurrence, which is what deduplication needs, and a late
  `FireTimeUtc` shows the lateness.
- **Quartz formats no key.** Each consumer owns its format; Wolverine's is Wolverine's.
- **No backfill trigger key on the struct.** Two backfills of one slot share `OccurrenceUtc`, and
  `Trigger.Key` as well, because a backfill names its trigger after the slot. `ScheduledFireTimeUtc`, when
  each backfill started its firing and the same on its retries, tells them apart. The XML docs and
  `how-tos/backfill.md` say so.
- **The marks survive retries and recovery.** Both live on the trigger's data, which a retry keeps and every
  recovery path copies: `FiringOccurrenceThroughAStoreTest` on both stores, `FiringOccurrenceRecoverySqliteTest`
  on all three recovery paths. The in-memory store has no recovery. A recovered retry or catch-up serves
  the time that attempt was due: #4272.
- **A stored trigger answers too (#4586, 4.11).** `trigger.GetFiringOrigin()` and `trigger.GetRequestedBy()`,
  extensions on `ITrigger`, for a page listing queued runs. `FiringOrigin` rather than an `IsManualFiring()`
  flag, because a backfill's trigger carries a requester as well and the listing meets both; one enum
  answers all three. They and `GetOccurrence` share one internal reading, so the stored trigger says what
  its firing will; `SchedulerConstants.RequestedBy` stays internal (#4512).
- **Not on 3.x.**

## A trigger's schedule in words (#4243)

`trigger.DescribeSchedule()` says a trigger's schedule in English, in its time zone:
`Every weekday at 07:00 (America/Chicago)`. Decided in 4.8:

- **Public, because tools outside the dashboard need it.** A Wolverine adapter feeding CritterWatch, and any
  page that lists Quartz schedules, would otherwise rebuild it, and CritterWatch can only phrase cron.
- **One extension, `TriggerScheduleDescriptionExtensions.DescribeSchedule(this ITrigger)`.** Not a member of
  `ITrigger` or of each trigger interface, so no interface grows and every hand-written trigger keeps
  compiling. It answers `null` for a kind it does not know.
- **Our own describer, English only.** CronExpressionDescriptor phrases cron only; the other four kinds and
  Quartz's cron extensions (`L`, `W`, `#`, the year field) must read the same way. A shape it cannot phrase is
  the expression itself, never a guess.
- **For display, not parseable.** The wording may change in any release. The XML docs and the page say so.
- **The listing describes its page where the triggers are stored.** Core `TriggerHeader` and the header
  query are unchanged. The HTTP API and the agent read the page's triggers in one batch and send
  `scheduleDescription` and `scheduleExpression` on each row; `HttpScheduler` hands them on through the
  internal `IScheduleDescribingScheduler`, which `DelegatingScheduler` forwards. A host older than 4.8 sends
  neither, and the dashboard shows a dash.

## A job timeout given as data (#4560)

`WithJobTimeout` gives a job, or one trigger of it, a budget kept as data: a schedule in an application's own
table, each row a cron expression and a timeout. Decided in 4.10:

- **A `QRTZ_` key, not a column.** It is `SchedulerConstants.JobTimeout` in the job's or the trigger's data,
  as `JobInput` is, so 4.10 needs no migration on `QRTZ_TRIGGERS` (the same call as `RequireSuccessWithin`'s,
  #4502). A column was built and dropped: the only reader is the middleware at fire time, no SQL searches on
  it, and the data already reaches every place the budget must, which the column did not: a manual run takes
  the job's, and a backfill slot and every recovery path copy the trigger's data. A 4.9 node keeps the key and
  ignores it.
- **On the job and on the trigger, the trigger's winning.** As a job input: the trigger's data is read first,
  then the job's, each map where it is rather than merged (#3802). A job's bounds every firing of it,
  `TriggerJob` included; a trigger's bounds one schedule. Then the type's `[JobTimeout]`, then
  `AddJobTimeout`'s default. Zero at any level is no timeout, as `[JobTimeout("00:00:00")]` is.
- **Extensions, not interface members.** `JobTimeoutExtensions`: `WithJobTimeout` on the two builders and the
  two configurators, `GetJobTimeout` on `IJobDetail` and `ITrigger`, as `RequireSuccessWithin` and
  `GetSuccessRequirement` are. No interface grows. `null` takes a budget away, which a rebuilt trigger needs:
  `GetTriggerBuilder()` carries its data.
- **The `"c"` form only.** Stored, read and written in a file as `TimeSpan`'s constant form. A bare `300` is
  refused rather than read as 300 days, and a value that does not parse is no budget, logged (1095) at every
  firing that reads it.
- **Enforcement stays with `AddJobTimeout`.** Where that call sits in the middleware chain decides what the
  budget covers, an execution-limit wait included, and the attribute has needed it since 4.0. A scheduler that
  fires a budget given as data with no middleware says so once (1094). It does not look for the attribute:
  that would add a lookup by type to every firing of every scheduler without the middleware.
- **A budget longer than a timer waits is timed in legs**, not refused: a budget is data that may be read on
  any node, so there is no startup to refuse it at.
- **Not added:** a `[CronTrigger]`/`[SimpleTrigger]` property (`[JobTimeout]` on the class covers a declared
  job), a typed `TriggerDetailsUpdate` member and HTTP field (the data map is both), and a job-level key in
  the scheduling files.
- **Not on 3.x**, which has `JobInterruptMonitorPlugin`'s `MaxRunTime`.

## A firing's cancellation cause, and a timeout's type (#4587)

`context.GetCancellationCause()` says why a firing's token was signalled, and a timeout fails with a
`JobTimeoutException` under the `JobExecutionException`. Decided in 4.11:

- **An extension returning an enum, not interface members**, for the reason `GetOccurrence` is one. A context
  Quartz did not build answers `External` once its token is signalled and `None` before. It never throws.
- **The first cause wins, recorded before the token is cancelled,** in the context's existing `interruption`
  word, so a callback on the token reads it. The timeout middleware records it, then interrupts through the
  public `InterruptFireInstance` as before: the token, `JobInterrupted` and the log are unchanged. The seam is an
  internal member of `JobExecutionContextImpl`, as `HandedBack` is, not a new interface.
- **The names.** `FiringCancellationCause` beside `FiringOrigin`. `None` is `0`, unlike `FiringOrigin`, because a
  token nothing signalled has no cause. `Interrupt` is every caller's interrupt: the API, the dashboard, HTTP,
  MCP, a `CancelPrevious` fire, and another node's request, which the running node delivers as an interrupt.
  `Shutdown` includes a firing then handed back: the hand-back is what happened next. `External` is a linked
  token or a context Quartz did not build, and a later request does not overwrite it.
- **`JobTimeoutException` is the cause, not a subclass.** `JobExecutionException` stays sealed. The shape is
  `JobReportedFailureException`'s, and `JobFailure` peels it, so `error.type`, the history and a pause reason
  name the timeout. The job's `OperationCanceledException` stays under it for its stack trace, so
  `GetBaseException()` still finds that cancellation: test the type.
- **`JobExecutionException.FromTimeout` builds it; its constructor is internal.** The factory is the public way to
  build what a listener is handed, as `FromReport` is for a reported failure (#4583), and the middleware builds
  both of its throws with it, so the two cannot drift. A job that throws its result threw an ordinary failure whose
  cause names a timeout, and reads `None`: nothing interrupted it.
- **A wrapping context ahead of the timeout records nothing.** A middleware before `AddJobTimeout` that hands
  `next` a context of its own leaves the timeout no `JobExecutionContextImpl` to record on: listeners read
  `Interrupt`, and the job, holding the wrapper, `External`.
- **Not added:** a value for a `CancelPrevious` supersession, which another node receives as a plain interrupt
  request, so the two could not be told apart everywhere; the cause on the execution history or `FiringResult`.

## A reschedule that keeps a pause (#4581)

`RescheduleJobWith(key, trigger, RescheduleJobOptions.KeepingPause)` keeps the replaced trigger's pause, decided by
the store in the replace. Decided in 4.11:

- **On the reschedule, not on `ScheduleJobOptions`.** `ScheduleJob` with `Replace` is an upsert through `AddTrigger`, a
  second store path that would need its own decision, and the dashboard's editor cannot use an upsert: it would bring
  back a trigger deleted while the dialog was open. Options rather than a flag, so the call can also store a pause of its
  own, which wins over the kept one.
- **A new name, not an overload**, as for every default member added to an existing operation: `IJobStore.StoreTrigger`
  beside `AddTrigger`, and the `PauseTriggerWith` family beside the reasonless pauses. Their remarks give the reason:
  the public API generator marks default implementations per method name, so an overload would blur which member
  carries the default in the baseline. An overload would not have broken `RescheduleJob(key, trigger, default)`: the
  existing member, with every argument given, wins overload resolution.
- **The store decides, through `IJobStore.ReplaceTriggerWith`.** Both stores decide under the lock a pause and a resume
  take, so neither is lost. A custom store cannot read an internal instruction on the trigger, so the options travel on
  the store contract. Both new members are default interface members whose default reads the pause, replaces and
  pauses again: correct, and not atomic, as `StoreTrigger`'s default is. That is the fallback a `Supports*` flag would
  have made the scheduler run, with no flag to forget.
- **One instruction on the trigger, one meaning.** The start's re-apply asks for `KeepPause` like any caller (#4128).
  `TriggerBase.ReplacesRunStateAsRead` stays, and means only "held to the row it was worked out from" (#4324).
- **"Paused" is what `GetTriggerState` says, whatever paused it.** A store cannot tell a pause of the trigger from its
  group's, since a group pause writes its record onto each trigger. The record kept is the one `GetTriggerPause`
  answers, on both stores. A replacement renamed into a group that is not paused stays paused.
- **Nothing to keep is nothing kept.** `Error`, `Complete`, `Blocked` and `Normal` are stored as `RescheduleJob` stores
  them. A continuation waits for its parent; an explicit pause of one is refused.
- **`HttpScheduler` keeps the pause in separate calls for a host older than 4.11**, rather than refusing as it refuses
  `ScheduleJobOptions.Paused` for one older than 4.4: the dashboard asks for `KeepPause` on every reschedule, and a
  refusal would stop it rescheduling anything on an older host.
- **The dashboard's editor and the MCP `reschedule` tool keep the pause on every reschedule.** Neither has a reason
  to resume a trigger by editing its schedule, and asking every time, rather than when the trigger was read as
  paused, keeps a pause made while the edit was open.
- **Not on 3.x.**

## Declared triggers kept as stored (#4580)

`SchedulingOptions.ExistingTriggers = ExistingTriggerHandling.Keep` replaces declared jobs at every start and leaves a
stored declared trigger as it is. Decided in 4.11:

- **One enum for triggers, beside the two switches, not a pair of booleans.** `OverwriteExistingJobs` and
  `OverwriteExistingTriggers` beside `OverwriteExistingData` would each contradict it. `Default` follows
  `OverwriteExistingData` and `IgnoreDuplicates`, which still decide for jobs, so every 4.10 combination is unchanged
  and no value contradicts either. The validator refuses an undefined value only.
- **A new enum, not `TriggerConflict`.** `TriggerConflict` (`Throw`, `Replace`, `Keep`, `KeepEarlier`) has no
  `Default` to follow the two switches with, and its `Keep` keeps only a pending trigger, where this one keeps any.
- **Per trigger, the same enum, in either direction.** `ITriggerConfigurator<TJob>.WithExistingTriggerHandling` is a
  default interface member. `TriggerBuilder<TJob>` implements it explicitly only: a builder handed to `IScheduler` is no
  declaration. The answer travels beside the trigger in `ISchedulerContent`, never on it, so nothing transient reaches a
  store. `Quartz:Schedule` has the key too; `[CronTrigger]` and `[SimpleTrigger]` take the scheduler's answer.
- **Left entirely alone.** Schedule, state, pause, data, calendar and the job it fires. A declaration naming another job
  is warned of with 5039; a replace keeps the stored job as well, as `RescheduleJob` always has. A declared trigger the
  store does not hold is created, one an operator deleted included.
- **A replaced job detail keeps nothing of the stored one.** A declared job's data is code, as its type and flags are
  (the issue's merge of the stored data map was not taken).
- **The scheduling files keep their directives.** `SchedulingOptions` never reached them; a file's processing
  directives decide, and the base processor answers `Default` for every trigger.
- **`IsDeclaredAtStartup` answers per trigger**: true only for one the next start replaces, or any declared trigger on a
  store that keeps nothing. Pruning still counts a kept trigger as declared.
- **A trigger stored by another node in the start's race is replaced** as before: it was created a moment ago from the
  same declarations, so there is no edit to keep.
- **Not on 3.x.**
