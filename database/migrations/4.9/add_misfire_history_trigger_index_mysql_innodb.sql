--
-- Quartz.NET schema migration -- add the misfire history trigger index
--
-- Introduced in Quartz.NET 4.9.0 (#4479)
--
-- MySQL only. Run the file matching your database; the other dialects live
-- alongside this one in the same folder.
--
-- STATUS
--   4.9  OPTIONAL, and RECOMMENDED with UsePersistentStore(s => s.UseExecutionHistory()).
--        Such a store runs without it, and it turns a read of one trigger's misfires from
--        a walk of the scheduler's into a seek. The History page reads a trigger's misfires
--        with its backfills, and without the index that read is slower than 4.8's.
--
--        Safe on a database without QRTZ_MISFIRE_HISTORY: the statement checks for the
--        table, and for the index, before it creates anything, and changes nothing there.
--
--        Safe under a mixed cluster: an index changes a statement's plan, never its result.
--
--   3.x  Not applicable.
--
-- IDX_QRTZ_MH_TRIG_TIME is (SCHED_NAME, TRIGGER_GROUP, TRIGGER_NAME, MISFIRE_TIME), the twin of
-- IDX_QRTZ_EH_TRIG_TIME: MisfireHistoryQuery.Trigger, read newest first, with or without the
-- trigger's backfills. Without it a page of one trigger's misfires reads the scheduler's
-- misfires by time until the page is full, and its count reads every one of them.
--
-- The misfire history is bounded by its retention, and the index costs one more write per
-- recorded misfire. On a large table, SQL Server builds it offline, so writes to the table
-- wait until it is built, unless you add WITH (ONLINE = ON) on an edition that has it;
-- MySQL builds it in place and lets writes through.
--
-- Replace 'QRTZ_' with your configured table prefix if different.
-- Every statement checks first, so this script is safe to run more than once.
--
-- !! FIRST RUN IN TEST ENVIRONMENT AGAINST A COPY OF YOUR PRODUCTION DATABASE !!
--

-- === The index a read of one trigger's misfires seeks on ===

SET @preparedStatement = (SELECT IF(
  (SELECT COUNT(*) FROM INFORMATION_SCHEMA.TABLES
   WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'QRTZ_MISFIRE_HISTORY') = 0
  OR (SELECT COUNT(*) FROM INFORMATION_SCHEMA.STATISTICS
   WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'QRTZ_MISFIRE_HISTORY' AND INDEX_NAME = 'IDX_QRTZ_MH_TRIG_TIME') > 0,
  'SELECT 1',
  'CREATE INDEX IDX_QRTZ_MH_TRIG_TIME ON QRTZ_MISFIRE_HISTORY(SCHED_NAME,TRIGGER_GROUP,TRIGGER_NAME,MISFIRE_TIME)'
));
PREPARE stmt FROM @preparedStatement;
EXECUTE stmt;
DEALLOCATE PREPARE stmt;
