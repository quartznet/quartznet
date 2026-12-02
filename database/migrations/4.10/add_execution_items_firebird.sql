--
-- Quartz.NET schema migration -- add the execution item columns
--
-- Introduced in Quartz.NET 4.10.0 (#4520)
--
-- Firebird only. Run the file matching your database; the other dialects live
-- alongside this one in the same folder.
--
-- STATUS
--   4.10 OPTIONAL, and only for a database that has QRTZ_EXECUTION_HISTORY -- one that
--        ran ../4.2/add_execution_history_firebird.sql or was created by 4.2 or later.
--        A store configured with UsePersistentStore(s => s.UseExecutionHistory()) writes
--        these columns with every history row, so it refuses to start without them. No
--        other scheduler reads the table. Run it beside
--        add_execution_requested_by_firebird.sql, in either order.
--
--        Do NOT run it against a database without QRTZ_EXECUTION_HISTORY: the statements
--        alter that table, and fail when the table is not there.
--
--        Safe under a mixed cluster: a 4.9 node's history rows name their own columns and
--        leave these NULL, and a 4.9 node never reads them. A 4.9 node or dashboard reading
--        a 4.10 row still sees its result, and a summary that names the failed items.
--
--   3.x  Not applicable.
--
-- On QRTZ_EXECUTION_HISTORY, what a run achieved for each thing it worked through, from
-- JobRunReport.Items:
--   ITEMS              the items as a JSON array, failed ones first, of at most 16 KB of
--                      ASCII; read by the single-entry read only. A large object, as
--                      METRICS is.
--   ITEM_COUNT         how many items the run reported, every one, listed or not.
--   FAILED_ITEM_COUNT  how many of them failed. The History page's "with failed items"
--                      filter reads FAILED_ITEM_COUNT > 0.
-- Nullable with no default. A run that reported no items, and a row a 4.9 node wrote, leave
-- them NULL, and the History page shows no item count.
--
-- Replace 'QRTZ_' with your configured table prefix if different.
-- Every statement checks first, so this script is safe to run more than once.
--
-- !! FIRST RUN IN TEST ENVIRONMENT AGAINST A COPY OF YOUR PRODUCTION DATABASE !!
--

SET TERM ^ ;
EXECUTE BLOCK AS
BEGIN
  IF (NOT EXISTS(SELECT 1 FROM RDB$RELATION_FIELDS
                 WHERE TRIM(RDB$RELATION_NAME) = 'QRTZ_EXECUTION_HISTORY'
                   AND TRIM(RDB$FIELD_NAME) = 'ITEMS')) THEN
    EXECUTE STATEMENT 'ALTER TABLE QRTZ_EXECUTION_HISTORY ADD ITEMS BLOB SUB_TYPE TEXT DEFAULT NULL';
END^
SET TERM ; ^
COMMIT;

SET TERM ^ ;
EXECUTE BLOCK AS
BEGIN
  IF (NOT EXISTS(SELECT 1 FROM RDB$RELATION_FIELDS
                 WHERE TRIM(RDB$RELATION_NAME) = 'QRTZ_EXECUTION_HISTORY'
                   AND TRIM(RDB$FIELD_NAME) = 'ITEM_COUNT')) THEN
    EXECUTE STATEMENT 'ALTER TABLE QRTZ_EXECUTION_HISTORY ADD ITEM_COUNT INTEGER DEFAULT NULL';
END^
SET TERM ; ^
COMMIT;

SET TERM ^ ;
EXECUTE BLOCK AS
BEGIN
  IF (NOT EXISTS(SELECT 1 FROM RDB$RELATION_FIELDS
                 WHERE TRIM(RDB$RELATION_NAME) = 'QRTZ_EXECUTION_HISTORY'
                   AND TRIM(RDB$FIELD_NAME) = 'FAILED_ITEM_COUNT')) THEN
    EXECUTE STATEMENT 'ALTER TABLE QRTZ_EXECUTION_HISTORY ADD FAILED_ITEM_COUNT INTEGER DEFAULT NULL';
END^
SET TERM ; ^
COMMIT;
