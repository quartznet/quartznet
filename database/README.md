# Quartz.NET database scripts

Scripts to run against a database with a database client. Since 4.0 a scheduler can also create a missing
schema itself when asked — see [What the scheduler runs](#what-the-scheduler-runs) — but **migrating** an
existing schema is always a manual step; nothing in Quartz does it.

```
database/
  tables/       fresh-install scripts -- one per database, creates the current schema
  migrations/   schema changes, grouped by the Quartz.NET version that introduced them
```

Branches:

- A migration **both branches can run** is byte-identical on `3.x` and `main`, so its path resolves on
  either. The **Branch** column below says which versions are on both.
- The `4.0` folder **lives on `main` only**. It is the 3.x → 4.0 upgrade path and its content is decided
  by 4.x's schema, so `3.x` links here instead of carrying a copy that would go stale.
- `tables/` is the *current* schema and differs by design: the 3.x schema on `3.x`, the 4.x one on
  `main`.

## Fresh install

Run the one script for your database from [`tables/`](tables). It creates the current schema in full,
including every column the migrations add; a new database needs nothing from `migrations/`.

- **Every script drops an existing Quartz schema before recreating it**, so running one against a live
  database destroys its data. To prevent that, set the `DropDb` variable declared above the drops to `0`
  (`@DropDb` on SQL Server and MySQL). SQLite has no variables: delete the block between the
  `BEGIN DROP TABLES` and `END DROP TABLES` markers. The rest only creates tables, and its
  `CREATE TABLE` statements are not guarded, so run it on a database with no Quartz tables.
- **The SQL Server scripts begin `USE [enter_db_name_here];`** — put your database name there, or SQL
  Server answers `Msg 911, Database 'enter_db_name_here' does not exist`. No other dialect names a
  database. The memory-optimized variant also has `[enter_path_here]`, for the filegroup's directory.

| Database | Script |
|---|---|
| SQL Server 2016+ | [`tables/tables_sqlServer.sql`](tables/tables_sqlServer.sql) |
| SQL Server, memory-optimized | [`tables/tables_sqlServerMOT.sql`](tables/tables_sqlServerMOT.sql) |
| SQL Server 2012/2014 | [`tables/tables_sqlServer_Below2016.sql`](tables/tables_sqlServer_Below2016.sql) |
| PostgreSQL | [`tables/tables_postgres.sql`](tables/tables_postgres.sql) |
| MySQL / MariaDB | [`tables/tables_mysql_innodb.sql`](tables/tables_mysql_innodb.sql) |
| Oracle | [`tables/tables_oracle.sql`](tables/tables_oracle.sql) |
| SQLite | [`tables/tables_sqlite.sql`](tables/tables_sqlite.sql) |
| Firebird | [`tables/tables_firebird.sql`](tables/tables_firebird.sql) |

## What the scheduler runs

A store configured with `SchemaProvisioning.CreateIfMissing` (`store.ProvisionSchema()` in code) creates a
missing schema at startup. It does **not** run the scripts above but a second set, embedded in
`Quartz.dll`, at
[`src/Quartz/Impl/AdoJobStore/Schema/create_<dialect>.sql`](../src/Quartz/Impl/AdoJobStore/Schema):

| Database | Script |
|---|---|
| SQL Server | [`create_sqlServer.sql`](../src/Quartz/Impl/AdoJobStore/Schema/create_sqlServer.sql) |
| PostgreSQL | [`create_postgres.sql`](../src/Quartz/Impl/AdoJobStore/Schema/create_postgres.sql) |
| MySQL / MariaDB | [`create_mysql_innodb.sql`](../src/Quartz/Impl/AdoJobStore/Schema/create_mysql_innodb.sql) |
| Oracle | [`create_oracle.sql`](../src/Quartz/Impl/AdoJobStore/Schema/create_oracle.sql) |
| SQLite | [`create_sqlite.sql`](../src/Quartz/Impl/AdoJobStore/Schema/create_sqlite.sql) |
| Firebird | [`create_firebird.sql`](../src/Quartz/Impl/AdoJobStore/Schema/create_firebird.sql) |

- **Six, not eight.** The memory-optimized and pre-2016 SQL Server variants are deliberate departures a
  person chooses for a deployment, so they have no counterpart here. Neither has a driver delegate of its
  own, so a store pointed at one and asked to provision creates the **standard** schema. Run those two by
  hand and leave the setting at `Validate`.
- **Do not run these by hand.** They are written for an ADO.NET provider: the table prefix is a `{0}`
  placeholder, statements are separated by a `--;;` line (not `GO`, `/` or `SET TERM`), and there are no
  `DECLARE`s or variables, since a provider is sent one statement at a time. Use [`tables/`](tables).
- **They are generated** from the schema model in `build/Build.DatabaseSchema.cs` by `dotnet fallout
  GenerateSchema`; CI's `VerifySchema` fails a build where they are out of step, so do not edit them.
  `SchemaScriptTest` parses each `tables/` script and its `create_` counterpart with one parser and compares
  their tables, columns and indexes; `SchemaProvisioningTest` provisions a real database of each dialect and
  compares its catalog with one built from `tables/`.
- **They only create.** Nothing drops or alters, so they are safe against an existing schema, and they are
  **not** an upgrade: they cannot add a column to an existing table. Only `migrations/` moves an existing
  schema forward.

## Upgrading an existing database

Each folder under `migrations/` is named for the Quartz.NET version that introduced the change. Run the
file whose suffix matches your database: `_sqlServer`, `_postgres`, `_mysql_innodb`, `_oracle`, `_sqlite`,
`_firebird`.

- **Apply every folder between your current and target versions, in ascending order, without skipping.**
  Migrations assume the earlier ones ran. Optional ones may be deferred but are cumulative: skipping 3.17
  and later running 3.19 still leaves you without the 3.17 column.
- Everything except the SQL Server 1.0→2.0 script checks before it acts, so re-running is a no-op and a
  partly applied migration can be re-run. SQLite's `ADD COLUMN` is the exception: it has no conditional
  DDL and fails on a second run — see the note in each SQLite file.

| Version | What changed | Status | Databases | Branch |
|---|---|---|---|---|
| [`2.0`](migrations/2.0) | Listener tables dropped, flag columns become `bit`, `SCHED_NAME` introduced across every table | Required from 1.x | SQL Server only (sample; adapt for others) | both |
| [`2.2`](migrations/2.2) | `SCHED_TIME` on `QRTZ_FIRED_TRIGGERS` (#113) | Required from 2.0/2.1 | all | both |
| [`2.6`](migrations/2.6) | `TIME_ZONE_ID` on `QRTZ_SIMPROP_TRIGGERS` and `QRTZ_CRON_TRIGGERS` (#136, #1985) | Required from ≤2.5 | all | both |
| [`3.0`](migrations/3.0) | `IMAGE` columns become `VARBINARY(MAX)` (#291) | Required from 2.6 | SQL Server only (no other dialect used `IMAGE`) | both |
| [`3.17`](migrations/3.17) | `MISFIRE_ORIG_FIRE_TIME` on `QRTZ_TRIGGERS` (#2899) | Optional on 3.x, **required on 4.x** | all | both |
| [`3.18`](migrations/3.18) | `EXECUTION_GROUP` on `QRTZ_TRIGGERS` and `QRTZ_FIRED_TRIGGERS` (#3004) | Optional on 3.x, **required on 4.x** | all | both |
| [`3.19`](migrations/3.19) | `PREFERRED_NODE` and `PREFERRED_NODE_AUTO` on `QRTZ_TRIGGERS` (#3013, #3144) | Optional on 3.x, **required on 4.x** | all | both |
| [`3.20`](migrations/3.20) | Index set realigned so every index leads with `SCHED_NAME`; prefix-redundant indexes dropped (#3203) | Optional, performance only | all | both |
| [`4.0`](migrations/4.0) | **Two files**: `schema_30_to_40_upgrade_<db>.sql` (columns and a table) and `schema_30_to_40_indexes_<db>.sql` (the 4.x index shape) — see [below](#upgrading-3x--4x-is-mandatory) | Upgrade **mandatory for 4.x** and safe during a mixed window; indexes optional, and wait for the last 3.x node | all | `main` only |
| [`4.2`](migrations/4.2) | `add_continuations_<db>.sql`: `CONTINUES_TRIGGER_NAME`, `CONTINUES_TRIGGER_GROUP` and `CONTINUATION_CONDITION` on `QRTZ_TRIGGERS`, for a trigger that waits in the store for another trigger's firing to end (#3805) | **Required on 4.2+**, safe during a mixed 4.1/4.2 window | all | `main` only |
| [`4.2`](migrations/4.2) | `add_execution_history_<db>.sql`: the `QRTZ_EXECUTION_HISTORY` and `QRTZ_MISFIRE_HISTORY` tables, a cluster-wide record of what ran and what was missed (#3771) | **Optional**: needed only with `UseExecutionHistory()`; safe under a mixed cluster, since a node without it neither writes nor reads these tables | all | `main` only |
| [`4.3`](migrations/4.3) | `add_fire_progress_<db>.sql`: `PROGRESS` and `PROGRESS_MESSAGE` on `QRTZ_FIRED_TRIGGERS`, what a running job last reported (#3874) | **Required on 4.3+**, safe during a mixed 4.2/4.3 window | all | `main` only |
| [`4.3`](migrations/4.3) | `add_execution_log_<db>.sql`: `EXECUTION_LOG` on `QRTZ_EXECUTION_HISTORY`, the log lines an execution wrote (#3874) | **Optional**: needed only with `UseExecutionHistory()`, and only after `4.2/add_execution_history_<db>.sql`; safe under a mixed cluster | all | `main` only |
| [`4.3`](migrations/4.3) | `add_overlap_policy_<db>.sql`: `OVERLAP_POLICY` on `QRTZ_TRIGGERS`, what a trigger does when a firing comes due while its last one runs (#3875) | **Required on 4.3+**, safe during a mixed 4.2/4.3 window; give a trigger a policy only once every node is 4.3 | all | `main` only |
| [`4.3`](migrations/4.3) | `add_misfire_reason_<db>.sql`: `REASON` on `QRTZ_MISFIRE_HISTORY`, a misfire told apart from a firing the overlap policy skipped (#3875) | **Optional**: needed only with `UseExecutionHistory()`, and only after `4.2/add_execution_history_<db>.sql`; safe under a mixed cluster | all | `main` only |
| [`4.3`](migrations/4.3) | `add_pause_reason_<db>.sql`: `PAUSE_REASON`, `PAUSED_BY` and `PAUSED_AT` on `QRTZ_TRIGGERS`, `QRTZ_PAUSED_TRIGGER_GRPS` and `QRTZ_PAUSED_JOB_GRPS`, why a trigger or group is paused (#3879) | **Required on 4.3+**, safe during a mixed 4.2/4.3 window; roll every node before relying on a reason | all | `main` only |
| [`4.4`](migrations/4.4) | `add_execution_outcome_<db>.sql`: `RESULT`, `SUMMARY`, `METRICS`, `MANUAL`, `FIRE_INSTANCE_ID`, `JOB_INPUT` and `JOB_INPUT_TOO_LARGE` on `QRTZ_EXECUTION_HISTORY`, the index `IDX_QRTZ_EH_JOB_TIME`, and the `QRTZ_JOB_STATUS` table: what a run reported and was given, and each job's rollup (#3958, #4012) | **Optional**: needed only with `UseExecutionHistory()`, and only after `4.2/add_execution_history_<db>.sql`; safe under a mixed cluster | all | `main` only |
| [`4.6`](migrations/4.6) | `add_scheduler_version_<db>.sql`: `QUARTZ_VERSION` on `QRTZ_SCHEDULER_STATE`, the Quartz version each node stamps at check-in, which decides whether a firing round may take no `TRIGGER_ACCESS` lock (#4067) | **Required on 4.6+**, safe during a mixed 4.5/4.6 window; a 4.6 node keeps the lock while any 4.5 node is live | all | `main` only |
| [`4.6`](migrations/4.6) | `add_fired_trigger_interrupt_<db>.sql`: `INTERRUPT_REQUESTED_TIME` on `QRTZ_FIRED_TRIGGERS`, an interrupt another node asked of the firing, which the node running it reads after each check-in (#4071) | **Required on 4.6+**, safe during a mixed 4.5/4.6 window; a 4.5 node never answers a request | all | `main` only |
| [`4.6`](migrations/4.6) | `add_trigger_misfire_threshold_<db>.sql`: `MISFIRE_THRESHOLD` on `QRTZ_TRIGGERS`, a trigger's own misfire threshold in milliseconds (#4070) | **Required on 4.6+**, safe during a mixed 4.5/4.6 window; a 4.5 node ignores the column, so give a trigger a threshold only once every node is 4.6 | all | `main` only |
| [`4.6`](migrations/4.6) | `add_execution_history_lookup_indexes_<db>.sql`: `IDX_QRTZ_EH_FIRE_INST` and `IDX_QRTZ_EH_TRIG_TIME` on `QRTZ_EXECUTION_HISTORY`, a firing's outcome and a trigger's history read by seek rather than scan (#4072) | **Optional**, performance only; changes nothing on a database without the history table, except on SQLite; safe under a mixed cluster | all | `main` only |
| [`4.7`](migrations/4.7) | `add_trigger_fixed_delay_<db>.sql`: `FIXED_DELAY` on `QRTZ_TRIGGERS`, a simple trigger whose interval is measured from the previous run's completion (#4140) | **Required on 4.7+**, safe during a mixed 4.6/4.7 window; a 4.6 node ignores the column, so measure from completion only once every node is 4.7 | all | `main` only |
| [`4.9`](migrations/4.9) | `add_trigger_status_<db>.sql`: the `QRTZ_TRIGGER_STATUS` table, each trigger's rollup of its own firings beside each job's (#4243) | **Optional**: needed only with `UseExecutionHistory()`; safe under a mixed cluster, since a 4.8 node never touches it | all | `main` only |
| [`4.9`](migrations/4.9) | `add_fired_trigger_occurrence_<db>.sql`: `OCCURRENCE_TIME` and `RETRY_ATTEMPT` on `QRTZ_FIRED_TRIGGERS`, the occurrence a firing serves and which attempt at it this is (#4272) | **Required on 4.9+**, safe during a mixed 4.8/4.9 window; a 4.8 node never names the columns, so its firings recover at the time the attempt was due with attempt `0` | all | `main` only |
| [`4.9`](migrations/4.9) | `add_execution_due_delay_origin_<db>.sql`: `DUE_TIME`, `START_DELAY`, `ORIGIN` and `EXCEPTION_TYPE` on `QRTZ_EXECUTION_HISTORY`, when a run was due, how late it started, why it ran and the type of what it threw (#4333) | **Optional**: needed only with `UseExecutionHistory()`; safe under a mixed cluster, since a 4.8 node writes its rows without them and never reads them | all | `main` only |
| [`4.9`](migrations/4.9) | `add_misfire_history_trigger_index_<db>.sql`: `IDX_QRTZ_MH_TRIG_TIME` on `QRTZ_MISFIRE_HISTORY`, a trigger's misfires read by seek rather than by walking the scheduler's (#4479) | **Optional, recommended with `UseExecutionHistory()`**: without it the History page's per-trigger misfires, read with their backfills, are slower than 4.8's; changes nothing on a database without the misfire history table, except on SQLite; safe under a mixed cluster | all | `main` only |
| [`4.10`](migrations/4.10) | `add_execution_requested_by_<db>.sql`: `REQUESTED_BY` on `QRTZ_EXECUTION_HISTORY`, who asked for a manual or backfill run (#4504); `add_execution_items_<db>.sql`: `ITEMS`, `ITEM_COUNT` and `FAILED_ITEM_COUNT` on it, what a run achieved per item (#4520) | **Optional**: needed only with `UseExecutionHistory()`; safe under a mixed cluster, since a 4.9 node writes its rows without it and never reads it | all | `main` only |

### Upgrading 3.x → 4.x is mandatory

3.x probes for `MISFIRE_ORIG_FIRE_TIME`, `EXECUTION_GROUP`, `PREFERRED_NODE` and `PREFERRED_NODE_AUTO` at
startup, warns when they are missing, and turns the feature off. **4.x has no probes** and requires all
four. It also adds what 3.x never had — `RETRY_POLICY` and `RETRY_ATTEMPT` on `QRTZ_TRIGGERS` (#3520),
both nullable with no default, and the `QRTZ_PAUSED_JOB_GRPS` table (#3336) — and validates its schema at
startup. So even a 3.x database with every optional migration needs [`migrations/4.0`](migrations/4.0),
which is **two files** run at different times:

| File | Status | When |
|---|---|---|
| `schema_30_to_40_upgrade_<db>.sql` | Mandatory | Now. It folds in 3.17, 3.18 and 3.19, every statement is guarded, and all of it is safe while 3.x nodes are still up. |
| `schema_30_to_40_indexes_<db>.sql` | Optional, performance only | Once the last 3.x node has shut down, or straight after the first file when nothing is running. It supersedes 3.20. |

- The index file lands the 4.x index shape. It drops and recreates `IDX_QRTZ_T_NFT_ST` as
  `(SCHED_NAME, TRIGGER_STATE, NEXT_FIRE_TIME ASC, PRIORITY DESC, MISFIRE_INSTR)`, Firebird excepted
  (#3510), and drops `IDX_QRTZ_T_NFT_ST_MISFIRE`, which that reshape left with no reader on any dialect
  (#3656).
- It waits because 3.x drives its misfire sweep from `IDX_QRTZ_T_NFT_ST_MISFIRE`; 4.x does not read it.
- Run it top to bottom: the reshape of `IDX_QRTZ_T_NFT_ST` comes before that drop, so a schema is never
  left with neither index. It is guarded throughout, so re-running changes nothing.
- A 4.x node starts against a database that has the first file and not the second; it scans where it
  would otherwise seek, which matters on a large schema.

**This is the only copy.** The `3.x` branch no longer carries one: the 3.x → 4.0 script follows 4.x's
schema, which changes here. Read the version of this folder that matches the 4.x you are upgrading to.

### Upgrading 4.0/4.1 → 4.2 is mandatory too

[`migrations/4.2`](migrations/4.2) is the first schema change since 4.0. It adds three nullable columns to
`QRTZ_TRIGGERS`. 4.2 names all three when it stores a trigger, so a 4.2 node refuses to start against a
database without them.

**Run it while 4.1 nodes are still running.** The columns are nullable with no default, so every existing
row stays valid. A 4.1 node's `INSERT` names its own columns, its acquisition and misfire sweeps select
`WAITING`, and its cluster recovery touches `ACQUIRED` and `BLOCKED`, so nothing a 4.1 node does on its own
picks up an `AWAITING` row.

But a 4.1 node reads a state string it does not recognise as waiting, so it *reports* an `AWAITING` row as
`Normal`, and two operations act on that:

- 4.1's single-trigger `PauseTrigger` writes `PAUSED` over the row, and a resume then makes it `WAITING`:
  the continuation fires without its parent.
- A 4.1 reschedule rewrites the row as an ordinary trigger that has forgotten what it waited for.
- (`PauseJob` and the group and batch pauses name the states they move, so they leave an `AWAITING` row
  alone.)

A 4.1 node also cannot **release or discard** a continuation: a parent completing there leaves its waiting triggers
where they are. Since 4.3 a node's misfire pass settles a continuation whose parent trigger no longer exists — a
spent one-off that completed on a 4.1 node — as a deleted parent is settled: `OnAnyOutcome` is released, any other
condition is parked in `ERROR`. A repeating parent's continuations still wait for its next completion on a 4.2+
node. So:

1. Run the migration.
2. Roll **every** node to 4.2.
3. Only then start scheduling continuations.

While any 4.1 node runs, do not pause, resume or reschedule a continuation from it. A cluster that
schedules its first continuation after the last node has rolled has none for a 4.1 node to touch.

A fresh install from [`tables/`](tables) already has the columns.

### The execution history's tables are optional

`add_execution_history_<db>.sql`, in the same folder, creates `QRTZ_EXECUTION_HISTORY` and
`QRTZ_MISFIRE_HISTORY`. Only `UsePersistentStore(store => store.UseExecutionHistory())` reads or writes
them; nothing else in the schema references them, and a scheduler that keeps no history never probes for
them. Run it when you want a cluster-wide execution history, at any time, or never.

- A store configured with `UseExecutionHistory()` refuses to start without them, naming this script.
- A fresh install from [`tables/`](tables), and `ProvisionSchema()`, create them anyway, so only a
  database created by 4.0 or 4.1 needs the file.
- Safe under a mixed cluster both ways: a 4.0 or 4.1 node cannot see these tables, and a 4.2 node that
  keeps no history neither writes nor reads them. Nodes that do share one history; every row carries the
  instance id that wrote it.

### Upgrading 4.2 → 4.3

[`migrations/4.3`](migrations/4.3) has five files.

| File | Status | What |
|---|---|---|
| `add_fire_progress_<db>.sql` | **Required** | `PROGRESS` and `PROGRESS_MESSAGE` on `QRTZ_FIRED_TRIGGERS`. A 4.3 node reads them whenever it lists what is running, and refuses to start without them. |
| `add_overlap_policy_<db>.sql` | **Required** | `OVERLAP_POLICY` on `QRTZ_TRIGGERS`. A 4.3 node reads and writes it with every trigger, and refuses to start without it. |
| `add_pause_reason_<db>.sql` | **Required** | `PAUSE_REASON`, `PAUSED_BY` and `PAUSED_AT` on `QRTZ_TRIGGERS`, `QRTZ_PAUSED_TRIGGER_GRPS` and `QRTZ_PAUSED_JOB_GRPS`. A 4.3 node writes them with every pause, and refuses to start without them. |
| `add_execution_log_<db>.sql` | Optional | `EXECUTION_LOG` on `QRTZ_EXECUTION_HISTORY`. Needed only with `UseExecutionHistory()`; run it after `4.2/add_execution_history_<db>.sql`, because it alters that table and fails where the table is missing. |
| `add_misfire_reason_<db>.sql` | Optional | `REASON` on `QRTZ_MISFIRE_HISTORY`. Needed only with `UseExecutionHistory()`; run it after `4.2/add_execution_history_<db>.sql`, for the same reason. |

- **Run them while 4.2 nodes are still running.** Every column is nullable with no default. A 4.2 node
  never names them: its firings show no progress, its history rows no log, and its misfire rows read as
  misfires.
- **Roll every node before giving a trigger an overlap policy.** A 4.2 node ignores the column and fires
  the trigger as `Default` does, overlapping.
- **Roll every node before relying on a pause reason.** A 4.2 node's pause records no reason, and its
  resume leaves the trigger's columns behind; a 4.3 node reports them only while the trigger is paused.
- A fresh install from [`tables/`](tables), and `ProvisionSchema()`, already have all fourteen columns.

### Upgrading 4.3 → 4.4

[`migrations/4.4`](migrations/4.4) has one file, and it is optional.

| File | Status | What |
|---|---|---|
| `add_execution_outcome_<db>.sql` | Optional | `RESULT`, `SUMMARY`, `METRICS`, `MANUAL`, `FIRE_INSTANCE_ID`, `JOB_INPUT` and `JOB_INPUT_TOO_LARGE` on `QRTZ_EXECUTION_HISTORY`, the index `IDX_QRTZ_EH_JOB_TIME`, and the `QRTZ_JOB_STATUS` table. Needed only with `UseExecutionHistory()`, which refuses to start without them. |

- **Run it only on a database that has `QRTZ_EXECUTION_HISTORY`.** Its first statement alters that
  table. A history 4.2 created needs 4.3's `add_execution_log_<db>.sql` and `add_misfire_reason_<db>.sql`
  first.
- **Safe under a mixed cluster.** The columns are nullable with no default. A 4.3 node leaves them `NULL`
  and never touches `QRTZ_JOB_STATUS`, so the rollup counts only 4.4 nodes' runs until every node is 4.4.
- The history is bounded by its retention, so the index builds in moments.
- A fresh install from [`tables/`](tables), and `ProvisionSchema()`, already have all of it.

### Upgrading 4.5 → 4.6

[`migrations/4.6`](migrations/4.6) has four files: three required, one optional. 4.5 changed no schema, so a
4.4 database takes the same step.

| File | Status | What |
|---|---|---|
| `add_scheduler_version_<db>.sql` | **Required** | `QUARTZ_VERSION` on `QRTZ_SCHEDULER_STATE`: the Quartz version the node runs, written at every check-in. A 4.6 node reads it for every live node, and refuses to start without it. |
| `add_fired_trigger_interrupt_<db>.sql` | **Required** | `INTERRUPT_REQUESTED_TIME` on `QRTZ_FIRED_TRIGGERS`: when another node asked for the firing to be interrupted. The node running it reads its own rows after each check-in. A 4.6 node refuses to start without it. |
| `add_trigger_misfire_threshold_<db>.sql` | **Required** | `MISFIRE_THRESHOLD` on `QRTZ_TRIGGERS`: a trigger's own misfire threshold in milliseconds, `NULL` for the store's. A 4.6 node reads and writes it with every trigger, and refuses to start without it. |
| `add_execution_history_lookup_indexes_<db>.sql` | Optional, performance only | `IDX_QRTZ_EH_FIRE_INST` on `(SCHED_NAME, FIRE_INSTANCE_ID)` and `IDX_QRTZ_EH_TRIG_TIME` on `(SCHED_NAME, TRIGGER_GROUP, TRIGGER_NAME, FIRED_TIME)`. A store with `UseExecutionHistory()` runs without them. |

- **Run all three required migrations while 4.5 nodes are still up.** The columns are nullable with no
  default, and a 4.5 node never names them, so its rows read `NULL`.
- **Then roll every node.** A 4.6 node fires a round of triggers whose jobs allow concurrent execution
  without the `TRIGGER_ACCESS` lock only while every live row carries 4.6 or later; while any live row is
  `NULL` it keeps the lock, as 4.5 did, and says so once (event 3517). It switches on its next check-in
  after the last 4.5 row ages out (event 3518). Nothing has to be configured for the rollout.
- **An interrupt reaches every node once every node is 4.6.** A 4.5 node never reads
  `INTERRUPT_REQUESTED_TIME`, so a request for its firing is recorded and never answered; a 4.6 node says
  so once per such node (event 3520).
- **Give a trigger a misfire threshold of its own only once every node is 4.6.** A 4.5 node ignores the
  column and judges every trigger by the store's `MisfireThreshold`.
- **The index migration changes nothing on a database without `QRTZ_EXECUTION_HISTORY`.** SQLite cannot
  check for the table, so run it there only on a database that has one. A history created before 4.4
  needs `4.4/add_execution_outcome_<db>.sql` first. Safe under a mixed cluster: an index changes plans, not
  results.
- A fresh install from [`tables/`](tables), and `ProvisionSchema()`, already have all three columns and
  both indexes.

### Upgrading 4.6 → 4.7

[`migrations/4.7`](migrations/4.7) has one file, and it is required.

| File | Status | What |
|---|---|---|
| `add_trigger_fixed_delay_<db>.sql` | **Required** | `FIXED_DELAY` on `QRTZ_TRIGGERS`: a simple trigger whose next run is the previous run's completion plus the interval, `NULL` for a fixed rate. A 4.7 node reads and writes it with every trigger, its firing rounds read it, and it refuses to start without it. |

- **Run it while 4.6 nodes are still up.** The column is nullable with no default, and a 4.6 node never
  names it, so its rows read `NULL`.
- **Make a trigger measure from completion only once every node is 4.7.** A 4.6 node ignores the column
  and runs the trigger at a fixed rate, beside a running firing of it.
- A fresh install from [`tables/`](tables), and `ProvisionSchema()`, already have the column.

### Upgrading 4.8 → 4.9

[`migrations/4.9`](migrations/4.9) holds four files: one required, three optional. 4.8 changed no schema, so a 4.7 database takes the same step.

| File | Status | What |
|---|---|---|
| `add_fired_trigger_occurrence_<db>.sql` | **Required** | `OCCURRENCE_TIME` and `RETRY_ATTEMPT` on `QRTZ_FIRED_TRIGGERS`: the occurrence a firing serves and which attempt at it this is, `NULL` on a row a 4.8 node wrote. A 4.9 node writes both when a firing starts and reads them when it recovers one, and refuses to start without them. |
| `add_trigger_status_<db>.sql` | Optional | The `QRTZ_TRIGGER_STATUS` table: one row per trigger, with `QRTZ_JOB_STATUS`'s columns, folded from that trigger's own firings. Needed only with `UseExecutionHistory()`, which refuses to start without it. |
| `add_execution_due_delay_origin_<db>.sql` | Optional | `DUE_TIME`, `START_DELAY`, `ORIGIN` and `EXCEPTION_TYPE` on `QRTZ_EXECUTION_HISTORY`: when a run was due, how late it started, why it ran and the type of what it threw. Needed only with `UseExecutionHistory()`, which refuses to start without it. |
| `add_misfire_history_trigger_index_<db>.sql` | Optional, recommended with `UseExecutionHistory()` | `IDX_QRTZ_MH_TRIG_TIME` on `(SCHED_NAME, TRIGGER_GROUP, TRIGGER_NAME, MISFIRE_TIME)`: one trigger's misfires, with or without its backfills, read by seek. A store with `UseExecutionHistory()` runs without it, but the History page reads a trigger's misfires with its backfills, and without the index that read is slower than 4.8's. |

- **Run the required script while 4.8 nodes are still up.** The columns are nullable with no default, and a 4.8 node never
  names them, so its rows read `NULL`.
- **A recovery serves the occurrence only for firings a 4.9 node recorded.** A firing a 4.8 node runs
  recovers at the time its attempt was due with attempt `0`, as it always has.
- **Run the three optional scripts at any time.** The trigger status script creates a table and alters nothing,
  the history columns script adds four nullable columns with no default, and the index script adds an index. A
  history created before 4.4 needs `4.4/add_execution_outcome_<db>.sql` as well.
- **Safe under a mixed cluster.** A 4.8 node never touches the trigger status table, so the trigger rollup counts only 4.9
  nodes' firings until every node is 4.9. Until then a trigger's last run can be older than its previous
  fire time, and a 4.8 node's success does not clear its failing count.
- **The four history columns are nullable with no default.** A 4.8 node writes history rows that leave them `NULL`,
  and never reads them; a 4.9 node's History page shows a dash for a due time and a delay it does not have,
  no badge for an origin it does not have, and the message alone for a failure whose type it does not have.
- **The index script changes nothing on a database without `QRTZ_MISFIRE_HISTORY`.** SQLite cannot check for the
  table, so run it there only on a database that has one. On a large table SQL Server builds it offline unless you
  add `WITH (ONLINE = ON)`, and MySQL builds it in place; the misfire history is bounded by its retention.
- A fresh install from [`tables/`](tables), and `ProvisionSchema()`, already have every column, the table and the index.

### Upgrading 4.9 → 4.10

[`migrations/4.10`](migrations/4.10) holds two optional files, both for the execution history. Run both, in either
order.

| File | Status | What |
|---|---|---|
| `add_execution_requested_by_<db>.sql` | Optional | `REQUESTED_BY` on `QRTZ_EXECUTION_HISTORY`: who asked for a manual or backfill run, the width and type of `PAUSED_BY`. Needed only with `UseExecutionHistory()`, which refuses to start without it. |
| `add_execution_items_<db>.sql` | Optional | `ITEMS`, `ITEM_COUNT` and `FAILED_ITEM_COUNT` on `QRTZ_EXECUTION_HISTORY`: the items a run reported through `JobRunReport.Items`, as a JSON array of at most 16 KB, and their counts. Needed only with `UseExecutionHistory()`, which refuses to start without them. |

- **Run them at any time.** The columns are nullable with no default. A 4.9 node writes history rows that leave
  them `NULL`, and never reads them; a 4.10 node's History page shows a dash for a requester it does not have,
  and no item count.
- **Safe under a mixed cluster.** The requester rides on the manual trigger's job data, not on
  `QRTZ_FIRED_TRIGGERS`: a run a 4.10 node asked for and a 4.9 node fired runs, recorded without a requester. A
  4.9 node or dashboard reading a row a 4.10 node wrote sees its result, and a summary that names the failed
  items.
- A fresh install from [`tables/`](tables), and `ProvisionSchema()`, already have the columns.

## Where these files moved

The scripts used to sit flat in `database/`, with the non-SQL Server dialects commented out inside each
file. Old links still work against release tags, for example
`https://github.com/quartznet/quartznet/blob/v3.19.1/database/schema_30_add_preferred_node.sql`.

| Old path | New path |
|---|---|
| `database/sqlserver_schema_10_to_20_upgrade.sql`<br>`database/schema_10_to_20_upgrade.sql` | `migrations/2.0/schema_10_to_20_upgrade_sqlServer.sql` |
| `database/schema_20_to_22_upgrade.sql` | `migrations/2.2/schema_20_to_22_upgrade_<db>.sql` |
| `database/schema_25_to_26_upgrade.sql` | `migrations/2.6/schema_25_to_26_upgrade_<db>.sql` |
| `database/schema_26_to_30.sql`<br>`database/schema_26_to_30_upgrade.sql` | `migrations/3.0/schema_26_to_30_upgrade_sqlServer.sql` |
| `database/schema_30_add_misfire_orig_fire_time.sql` | `migrations/3.17/add_misfire_orig_fire_time_<db>.sql` |
| `database/schema_30_add_execution_group.sql` | `migrations/3.18/add_execution_group_<db>.sql` |
| `database/schema_30_add_preferred_node.sql` | `migrations/3.19/add_preferred_node_<db>.sql` |
| `database/schema_30_drop_redundant_indexes.sql`<br>`database/schema_30_postgres_index_realignment.sql`<br>`database/schema_30_sqlite_indexes.sql` | `migrations/3.20/index_alignment_<db>.sql` |
| `database/schema_30_to_40_upgrade.sql` | `migrations/4.0/schema_30_to_40_upgrade_<db>.sql`, and its index half `migrations/4.0/schema_30_to_40_indexes_<db>.sql` |

## Adding a migration

Everything under `migrations/` except the `2.0` and `3.0` folders is **generated**; hand edits are
overwritten.

1. Add the change to every `tables/tables_*.sql`, so fresh installs get it.
2. Add it to the schema model in `build/Build.DatabaseSchema.cs`, with `AddedBy` on a column or index a
   table that already exists gains, and run `dotnet fallout GenerateSchema`. That regenerates the
   provisioning scripts, the Weasel models (`src/Quartz.Weasel.*/Generated/QuartzTables.g.cs`) and the EF Core
   model (`src/Quartz.EntityFrameworkCore/Generated/`), so a scheduler that provisions its own schema, one
   Weasel manages and one whose tables are in an EF Core model get it too. CI runs `VerifySchema`,
   and `SchemaScriptTest` compares the two sets object by object; a change in only one fails both.
3. Describe the change once in `build/Build.DatabaseMigrations.Scripts.cs`, and fold it into the `4.0`
   script there too if it is a 3.x change.
4. Run `dotnet fallout GenerateMigrations` and commit the result. CI runs `VerifyMigrations`, so a
   definition change without a regenerated script fails the build.
5. Add each new table and column to `src/Quartz/Impl/AdoJobStore/AdoConstants.cs` with the migration that
   makes it: `MigratedColumnNames` when every scheduler needs it, `OptionalTableNames` or
   `OptionalColumnNames` when only an opt-in feature does. Startup probes those lists and names the script;
   `MigratedColumnTest` holds them to the scripts.
6. If **both branches can run the change**, mirror the new `migrations/` folder and its definition to `3.x`
   in a companion pull request: a migration both branches can run must stay byte-identical, or a documented
   path 404s on the branch that lacks it (#3218). A **4.x-only** change has no companion. Either way the
   `4.0` fold happens here, since `3.x` does not carry that folder. `tables/` and this README describe
   their own branch and are not mirrored verbatim.
7. Add a section to the schema-changes page in the documentation (docs live on `main` only).

The `2.0` and `3.0` migrations are hand-written SQL Server-only historical scripts that predate this
layout and have no per-dialect variants.
