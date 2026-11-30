-- CompleteQuartzSchema

-- nothing

-- MoveQuartzTablesFromAppAny

DECLARE @var nvarchar(max);
SELECT @var = QUOTENAME([d].[name])
FROM [sys].[default_constraints] [d]
INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
WHERE ([d].[parent_object_id] = OBJECT_ID(N'[quartz].[QRTZ_SIMPROP_TRIGGERS]') AND [c].[name] = N'STR_PROP_1');
IF @var IS NOT NULL EXEC(N'ALTER TABLE [quartz].[QRTZ_SIMPROP_TRIGGERS] DROP CONSTRAINT ' + @var + ';');
ALTER TABLE [quartz].[QRTZ_SIMPROP_TRIGGERS] ALTER COLUMN [STR_PROP_1] nvarchar(512) NULL;

DECLARE @var1 nvarchar(max);
SELECT @var1 = QUOTENAME([d].[name])
FROM [sys].[default_constraints] [d]
INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
WHERE ([d].[parent_object_id] = OBJECT_ID(N'[quartz].[QRTZ_SIMPROP_TRIGGERS]') AND [c].[name] = N'STR_PROP_2');
IF @var1 IS NOT NULL EXEC(N'ALTER TABLE [quartz].[QRTZ_SIMPROP_TRIGGERS] DROP CONSTRAINT ' + @var1 + ';');
ALTER TABLE [quartz].[QRTZ_SIMPROP_TRIGGERS] ALTER COLUMN [STR_PROP_2] nvarchar(512) NULL;

DECLARE @var2 nvarchar(max);
SELECT @var2 = QUOTENAME([d].[name])
FROM [sys].[default_constraints] [d]
INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
WHERE ([d].[parent_object_id] = OBJECT_ID(N'[quartz].[QRTZ_SIMPROP_TRIGGERS]') AND [c].[name] = N'STR_PROP_3');
IF @var2 IS NOT NULL EXEC(N'ALTER TABLE [quartz].[QRTZ_SIMPROP_TRIGGERS] DROP CONSTRAINT ' + @var2 + ';');
ALTER TABLE [quartz].[QRTZ_SIMPROP_TRIGGERS] ALTER COLUMN [STR_PROP_3] nvarchar(512) NULL;

DROP INDEX [IDX_QRTZ_FT_INST_JOB_REQ_RCVRY] ON [quartz].[QRTZ_FIRED_TRIGGERS];
DECLARE @var3 nvarchar(max);
SELECT @var3 = QUOTENAME([d].[name])
FROM [sys].[default_constraints] [d]
INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
WHERE ([d].[parent_object_id] = OBJECT_ID(N'[quartz].[QRTZ_FIRED_TRIGGERS]') AND [c].[name] = N'INSTANCE_NAME');
IF @var3 IS NOT NULL EXEC(N'ALTER TABLE [quartz].[QRTZ_FIRED_TRIGGERS] DROP CONSTRAINT ' + @var3 + ';');
ALTER TABLE [quartz].[QRTZ_FIRED_TRIGGERS] ALTER COLUMN [INSTANCE_NAME] nvarchar(200) NOT NULL;
CREATE INDEX [IDX_QRTZ_FT_INST_JOB_REQ_RCVRY] ON [quartz].[QRTZ_FIRED_TRIGGERS] ([SCHED_NAME], [INSTANCE_NAME], [REQUESTS_RECOVERY]);

DECLARE @var4 nvarchar(max);
SELECT @var4 = QUOTENAME([d].[name])
FROM [sys].[default_constraints] [d]
INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
WHERE ([d].[parent_object_id] = OBJECT_ID(N'[quartz].[QRTZ_FIRED_TRIGGERS]') AND [c].[name] = N'IS_NONCONCURRENT');
IF @var4 IS NOT NULL EXEC(N'ALTER TABLE [quartz].[QRTZ_FIRED_TRIGGERS] DROP CONSTRAINT ' + @var4 + ';');
ALTER TABLE [quartz].[QRTZ_FIRED_TRIGGERS] ALTER COLUMN [IS_NONCONCURRENT] bit NULL;

ALTER TABLE [quartz].[QRTZ_TRIGGERS] DROP CONSTRAINT [FK_QRTZ_TRIGGERS_QRTZ_JOB_DETAILS_SCHED_NAME_JOB_NAME_JOB_GROUP];

ALTER TABLE [quartz].[QRTZ_TRIGGERS] ADD CONSTRAINT [FK_QRTZ_TRIGGERS_QRTZ_JOB_DETAILS_SCHED_NAME_JOB_NAME_JOB_GROUP] FOREIGN KEY ([SCHED_NAME], [JOB_NAME], [JOB_GROUP]) REFERENCES [quartz].[QRTZ_JOB_DETAILS] ([SCHED_NAME], [JOB_NAME], [JOB_GROUP]);

ALTER TABLE [quartz].[QRTZ_BLOB_TRIGGERS] DROP CONSTRAINT [FK_QRTZ_BLOB_TRIGGERS_QRTZ_TRIGGERS_SCHED_NAME_TRIGGER_NAME_TRIGGER_GROUP];

CREATE TABLE [quartz].[QRTZ_TRIGGER_STATUS] (
    [SCHED_NAME] nvarchar(120) NOT NULL,
    [TRIGGER_GROUP] nvarchar(150) NOT NULL,
    [TRIGGER_NAME] nvarchar(150) NOT NULL,
    [FIRST_FIRED_TIME] bigint NOT NULL,
    [LAST_FIRED_TIME] bigint NOT NULL,
    [LAST_RESULT] int NOT NULL,
    [LAST_RUN_TIME] bigint NOT NULL,
    [LAST_INSTANCE_NAME] nvarchar(200) NOT NULL,
    [LAST_ENTRY_ID] nvarchar(140) NULL,
    [LAST_SUMMARY] nvarchar(1000) NULL,
    [LAST_SUCCESS_TIME] bigint NULL,
    [LAST_FAILURE_TIME] bigint NULL,
    [LAST_FAILURE_MESSAGE] nvarchar(1000) NULL,
    [CONSECUTIVE_FAILURES] int NOT NULL DEFAULT 0,
    [RUN_COUNT] bigint NOT NULL DEFAULT CAST(0 AS bigint),
    [FAILURE_COUNT] bigint NOT NULL DEFAULT CAST(0 AS bigint),
    CONSTRAINT [PK_QRTZ_TRIGGER_STATUS] PRIMARY KEY ([SCHED_NAME], [TRIGGER_GROUP], [TRIGGER_NAME])
);

ALTER TABLE [quartz].[QRTZ_EXECUTION_HISTORY] ADD [DUE_TIME] bigint NULL;

ALTER TABLE [quartz].[QRTZ_EXECUTION_HISTORY] ADD [START_DELAY] bigint NULL;

ALTER TABLE [quartz].[QRTZ_EXECUTION_HISTORY] ADD [ORIGIN] int NULL;

ALTER TABLE [quartz].[QRTZ_EXECUTION_HISTORY] ADD [EXCEPTION_TYPE] nvarchar(200) NULL;

CREATE INDEX [IDX_QRTZ_EH_JOB_TIME] ON [quartz].[QRTZ_EXECUTION_HISTORY] ([SCHED_NAME], [JOB_GROUP], [JOB_NAME], [FIRED_TIME]);

CREATE INDEX [IDX_QRTZ_EH_FIRE_INST] ON [quartz].[QRTZ_EXECUTION_HISTORY] ([SCHED_NAME], [FIRE_INSTANCE_ID]);

CREATE INDEX [IDX_QRTZ_EH_TRIG_TIME] ON [quartz].[QRTZ_EXECUTION_HISTORY] ([SCHED_NAME], [TRIGGER_GROUP], [TRIGGER_NAME], [FIRED_TIME]);

CREATE INDEX [IDX_QRTZ_MH_TRIG_TIME] ON [quartz].[QRTZ_MISFIRE_HISTORY] ([SCHED_NAME], [TRIGGER_GROUP], [TRIGGER_NAME], [MISFIRE_TIME]);

ALTER TABLE [quartz].[QRTZ_FIRED_TRIGGERS] ADD [OCCURRENCE_TIME] bigint NULL;

ALTER TABLE [quartz].[QRTZ_FIRED_TRIGGERS] ADD [RETRY_ATTEMPT] int NULL;