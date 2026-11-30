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

using System.Data.Common;

namespace Quartz.Impl.AdoJobStore;

/// <summary>
/// This is a driver delegate for the MySQL ADO.NET driver.
/// </summary>
/// <author>Marko Lahma</author>
public class MySQLDelegate : StdAdoDelegate
{
    /// <inheritdoc />
    protected override string? SchemaResourceName => "Quartz.Impl.AdoJobStore.Schema.create_mysql_innodb.sql";

    /// <summary>
    /// MySQL pages with LIMIT/OFFSET rather than the ANSI clause.
    /// </summary>
    /// <remarks>
    /// MySQL has no OFFSET-only form: skipping without limiting is written as a LIMIT of the largest
    /// BIGINT UNSIGNED value, which is what the manual prescribes.
    /// </remarks>
    protected override string ApplyPaging(string sql, bool takeLimited)
    {
        return takeLimited
            ? sql + " LIMIT @" + SqlParameters.PageTake + " OFFSET @" + SqlParameters.PageSkip
            : sql + " LIMIT 18446744073709551615 OFFSET @" + SqlParameters.PageSkip;
    }

    /// <summary>
    /// Binds the LIMIT/OFFSET parameters in the order the clause names them, which is the reverse of
    /// the ANSI clause's order and matters to providers that bind positionally.
    /// </summary>
    protected override void AddPagingParameters(DbCommand cmd, int skip, int take, bool takeLimited)
    {
        if (takeLimited)
        {
            AddCommandParameter(cmd, SqlParameters.PageTake, take);
        }

        AddCommandParameter(cmd, SqlParameters.PageSkip, skip);
    }

    /// <summary>
    /// MySQL limits rows with a trailing <c>LIMIT n</c>.
    /// </summary>
    protected override SqlRowLimit GetRowLimit(int count) => SqlRowLimit.AtStatementEnd("LIMIT", count);

    /// <summary>
    /// MySQL reads <c>||</c> as a logical OR unless the server runs in <c>PIPES_AS_CONCAT</c> mode,
    /// so strings are joined with <c>CONCAT</c>.
    /// </summary>
    internal override string HistoryKeyExpression(string groupColumn, string nameColumn)
    {
        return "LOWER(CONCAT(" + groupColumn + ", '.', " + nameColumn + "))";
    }

    /// <summary>
    /// MySQL's <c>/</c> divides exactly, so the run statistics name a bucket with <c>DIV</c>, which divides
    /// integers as integers.
    /// </summary>
    internal override string HistoryStatisticsBucketExpression => StdAdoConstants.SqlStatisticsBucketByIntegerDivide;

    /// <summary>
    /// The optimizer hint a count of one trigger's executions and each read of rows of its run statistics carry: they
    /// read <c>IDX_*_EH_TRIG_TIME</c>.
    /// </summary>
    /// <remarks>
    /// A hint names the table as the query block names it, which is unaliased here, and takes the prefix without its
    /// schema, as the index names do: MySQL takes no schema in a hint's table name.
    /// </remarks>
    private const string SqlExecutionHistoryTriggerIndexHint =
        "/*+ INDEX({1}" + AdoConstants.TableExecutionHistory + " IDX_{1}EH_TRIG_TIME) */ ";

    /// <summary>
    /// The optimizer hint a page of one trigger's misfires carries: <c>IDX_*_MH_MISFIRE_TIME</c> does not order it.
    /// </summary>
    private const string SqlMisfireHistoryPageHint =
        "/*+ NO_ORDER_INDEX({1}" + AdoConstants.TableMisfireHistory + " IDX_{1}MH_MISFIRE_TIME) */ ";

    /// <summary>The optimizer hint a count of one trigger's misfires carries: it reads <c>IDX_*_MH_TRIG_TIME</c>.</summary>
    private const string SqlMisfireHistoryTriggerIndexHint =
        "/*+ INDEX({1}" + AdoConstants.TableMisfireHistory + " IDX_{1}MH_TRIG_TIME) */ ";

    /// <summary>
    /// Optimizer hints that read one trigger's history through the trigger indexes: a misfire page is not ordered by the
    /// time index, and a count and the run statistics read the trigger index. An execution page carries none.
    /// </summary>
    /// <remarks>
    /// <para>
    /// MySQL 8.0 prices a read of the primary key by pages and a range of a secondary index by rows, so for a trigger
    /// with many rows it reads the whole scheduler's. A misfire page it read by walking the time index backwards until
    /// the trigger's rows filled it, and a count and the statistics through the primary key. Over 1.2 million executions
    /// and 1.1 million misfires, for a trigger with 200,000 executions and 100,000 misfires, MySQL 8.0.46 took:
    /// </para>
    /// <list type="bullet">
    /// <item>a misfire page 753 ms, and 1.1 ms hinted; one 10,000 rows deep 889 ms, and 27 ms;</item>
    /// <item>a misfire count 296 ms, and 41 ms; an execution count 437 ms, and 82 ms;</item>
    /// <item>the run statistics of 30 days 1,307 ms, and 777 ms.</item>
    /// </list>
    /// <para>
    /// The reads with the trigger's backfills gained as much, and a trigger with a few hundred rows read the same in
    /// about a millisecond either way. A misfire page is not hinted <c>INDEX</c>: with it, MySQL read the trigger's whole
    /// range and sorted it, 212 ms. Kept off the time index, it reads the trigger index backwards, already in the page's
    /// order, and stops at the page.
    /// </para>
    /// <para>
    /// An execution page is not hinted at all. MySQL already read its first page in 1.6 ms. And without the optional
    /// 4.6 trigger index, keeping it off the time index leaves no ordered read: it sorts the scheduler's executions,
    /// 0.7 ms became 450 ms.
    /// </para>
    /// <para>
    /// A hint that names an index the database lacks is ignored with a warning, where <c>FORCE INDEX</c> fails the
    /// statement. Without the optional 4.9 misfire index, a misfire count reads as 4.8's did. A misfire page, still kept
    /// off the time index, reads every misfire of the scheduler and sorts them. That beat the walk for a trigger whose
    /// misfires are old, 685 ms against 390 ms. It is slower than 4.8 for a trigger misfiring now, 0.5 ms against 275 ms.
    /// The 4.9 script is the remedy.
    /// </para>
    /// <para>
    /// MySQL before 8.0.20, and MariaDB 12.0, have none of these hints and ignore them with a warning. MariaDB before
    /// 12.0 reads them as a comment, and applies them from 12.1.
    /// </para>
    /// </remarks>
    internal override string HistoryTriggerReadHint(HistoryTriggerRead read) => read switch
    {
        HistoryTriggerRead.ExecutionCount or HistoryTriggerRead.ExecutionStatistics => SqlExecutionHistoryTriggerIndexHint,
        HistoryTriggerRead.MisfirePage => SqlMisfireHistoryPageHint,
        HistoryTriggerRead.MisfireCount => SqlMisfireHistoryTriggerIndexHint,
        _ => string.Empty
    };

    /// <summary>
    /// The acquisition statement carries a FORCE INDEX hint pointing at IDX_*_T_NFT_ST.
    /// </summary>
    protected override string GetSelectNextTriggerToAcquireSql(TriggerAcquisitionSqlShape shape)
    {
        return base.GetSelectNextTriggerToAcquireSql(shape)
            .Replace("{0}TRIGGERS t", "{0}TRIGGERS t FORCE INDEX (IDX_{1}T_NFT_ST)");
    }

    /// <summary>
    /// The misfire recovery statement carries a FORCE INDEX hint pointing at IDX_*_T_NFT_ST — the
    /// acquisition index, not IDX_*_T_NFT_ST_MISFIRE. The hint attaches to the aliased TRIGGERS table,
    /// since this statement joins the type tables onto it rather than selecting from TRIGGERS alone.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It named the misfire index until <see href="https://github.com/quartznet/quartznet/issues/3608">#3608</see>
    /// measured what that costs. The sweep filters on SCHED_NAME and TRIGGER_STATE by equality, ranges
    /// on NEXT_FIRE_TIME, orders by NEXT_FIRE_TIME ASC, PRIORITY DESC and keeps MISFIRE_INSTR as a
    /// residual — which is exactly the acquisition index's shape since
    /// <see href="https://github.com/quartznet/quartznet/issues/3510">#3510</see> reshaped it, and is
    /// nothing like <c>(SCHED_NAME, MISFIRE_INSTR, NEXT_FIRE_TIME, TRIGGER_STATE)</c>, whose second
    /// column is compared with <c>&lt;&gt;</c> and so stops the seek dead. Every other dialect's
    /// optimizer had already worked this out and picks the acquisition index on its own; MySQL is the
    /// one that cannot, because this hint tells it not to. Measured on a 100,000-trigger table with a
    /// 5,000-row backlog: 15,561 buffer pool reads and 66 ms became 129 reads and 0.7 ms.
    /// </para>
    /// <para>
    /// Applied whatever the batch size, including an unlimited sweep. It used to be skipped for the
    /// unlimited one, which was an artefact of the row limit and the hint sharing an early return
    /// rather than a decision: the index a statement should read is not a function of how many rows
    /// it returns, and an unlimited sweep is the case that reads the most.
    /// </para>
    /// </remarks>
    protected override string GetSelectMisfiredTriggersToRecoverSql(int count)
    {
        return base.GetSelectMisfiredTriggersToRecoverSql(count)
            .Replace("{0}TRIGGERS t", "{0}TRIGGERS t FORCE INDEX (IDX_{1}T_NFT_ST)");
    }

    /// <summary>
    /// The counting form of the misfire scan carries the same FORCE INDEX hint, on the unaliased table.
    /// </summary>
    /// <remarks>
    /// Its predicate is the recovery statement's without the ORDER BY, so it wants the same index for
    /// the same reason — and it is the cheap peek every misfire-handler pass starts with, so it runs
    /// far more often than the sweep it guards. Measured on the same table with nothing misfired at
    /// all: 4,594 buffer pool reads and 111 ms became 8 reads and 0.7 ms.
    /// </remarks>
    protected override string GetCountMisfiredTriggersInStateSql()
    {
        return base.GetCountMisfiredTriggersInStateSql()
            .Replace("{0}TRIGGERS WHERE", "{0}TRIGGERS FORCE INDEX (IDX_{1}T_NFT_ST) WHERE");
    }
}
