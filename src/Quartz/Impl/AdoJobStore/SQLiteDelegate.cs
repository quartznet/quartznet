/*
* Copyright 2004-2009 James House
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

using System.Data.Common;

namespace Quartz.Impl.AdoJobStore;

/// <summary>
/// This is a driver delegate for the SQLiteDelegate ADO.NET driver.
/// </summary>
/// <author>Marko Lahma</author>
public class SQLiteDelegate : StdAdoDelegate
{
    /// <summary>
    /// Changes nothing. SQLite takes its write lock as an <c>UPDATE</c> begins, whichever rows it then finds.
    /// </summary>
    private static readonly string sqlTakeWriteLock =
        $"UPDATE {StdAdoConstants.TablePrefixSubst}{AdoConstants.TableLocks} SET {AdoConstants.ColumnLockName} = {AdoConstants.ColumnLockName} WHERE 1 = 0";

    /// <inheritdoc />
    protected override string? SchemaResourceName => "Quartz.Impl.AdoJobStore.Schema.create_sqlite.sql";

    /// <summary>
    /// SQLite pages with LIMIT/OFFSET rather than the ANSI clause. A negative LIMIT means no limit,
    /// which is how SQLite writes an offset without one.
    /// </summary>
    protected override string ApplyPaging(string sql, bool takeLimited)
    {
        return takeLimited
            ? sql + " LIMIT @" + SqlParameters.PageTake + " OFFSET @" + SqlParameters.PageSkip
            : sql + " LIMIT -1 OFFSET @" + SqlParameters.PageSkip;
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
    /// SQLite limits rows with a trailing <c>LIMIT n</c>.
    /// </summary>
    protected override SqlRowLimit GetRowLimit(int count) => SqlRowLimit.AtStatementEnd("LIMIT", count);

    /// <summary>
    /// Makes sure that the transaction has SQLite's write lock, waiting for a transaction that has it as long as
    /// the command timeout allows.
    /// </summary>
    /// <remarks>
    /// For a transaction the application began, which has the lock already unless it is a deferred one. A deferred
    /// one gets it here, before the operation reads anything: a transaction that has read keeps a writer from
    /// committing, and would then wait for that writer's lock.
    /// </remarks>
    internal async ValueTask TakeWriteLock(ConnectionAndTransactionHolder conn, CancellationToken cancellationToken)
    {
        try
        {
            using DbCommand cmd = PrepareCommand(conn, ReplaceTablePrefix(sqlTakeWriteLock));
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Throw.LockException("Failure obtaining SQLite's write lock in the enlisted transaction: " + e.Message, e);
        }
    }
}
