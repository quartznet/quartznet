--
-- Quartz.NET schema migration -- add the execution requested-by column
--
-- Introduced in Quartz.NET 4.10.0 (#4504)
--
-- MySQL only. Run the file matching your database; the other dialects live
-- alongside this one in the same folder.
--
-- STATUS
--   4.10 OPTIONAL, and only for a database that has QRTZ_EXECUTION_HISTORY -- one that
--        ran ../4.2/add_execution_history_mysql_innodb.sql or was created by 4.2 or later.
--        A store configured with UsePersistentStore(s => s.UseExecutionHistory()) writes
--        this column with every history row, so it refuses to start without it. No
--        other scheduler reads the table.
--
--        Do NOT run it against a database without QRTZ_EXECUTION_HISTORY: the statement
--        alters that table, and fails when the table is not there.
--
--        Safe under a mixed cluster: a 4.9 node's history rows name their own columns and
--        leave this NULL, and a 4.9 node never reads it. The requester itself rides on the
--        manual trigger's job data, so a run a 4.10 node asked for and a 4.9 node fired
--        runs, recorded without a requester.
--
--   3.x  Not applicable.
--
-- On QRTZ_EXECUTION_HISTORY, who asked for a manual or backfill run:
--   REQUESTED_BY  TriggerJobOptions.RequestedBy or BackfillOptions.RequestedBy, or the
--                 caller the HTTP API, MCP or the dashboard recorded: a user name or an
--                 application's own audit entry id, cut to 200 characters. The width and
--                 type of PAUSED_BY, which records the same fact for a pause.
-- Nullable with no default. A scheduled run names nobody, a row a 4.9 node wrote leaves it
-- NULL, and the History page shows a dash for a requester it does not have.
--
-- Replace 'QRTZ_' with your configured table prefix if different.
-- Every statement checks first, so this script is safe to run more than once.
--
-- !! FIRST RUN IN TEST ENVIRONMENT AGAINST A COPY OF YOUR PRODUCTION DATABASE !!
--

SET @preparedStatement = (SELECT IF(
  (SELECT COUNT(*) FROM INFORMATION_SCHEMA.COLUMNS
   WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'QRTZ_EXECUTION_HISTORY' AND COLUMN_NAME = 'REQUESTED_BY') > 0,
  'SELECT 1',
  'ALTER TABLE QRTZ_EXECUTION_HISTORY ADD COLUMN REQUESTED_BY VARCHAR(200) NULL'
));
PREPARE alterIfNotExists FROM @preparedStatement;
EXECUTE alterIfNotExists;
DEALLOCATE PREPARE alterIfNotExists;
