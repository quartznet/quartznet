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

using System;
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;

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
        $"UPDATE {TablePrefixSubst}{TableLocks} SET {ColumnLockName} = {ColumnLockName} WHERE 1 = 0";

#if !NETFRAMEWORK
    private System.Reflection.MethodInfo? getFieldValueMethod;
#endif

    /// <summary>
    /// Gets the select next trigger to acquire SQL clause.
    /// SQLite version with LIMIT support.
    /// </summary>
    /// <returns></returns>
    protected override string GetSelectNextTriggerToAcquireSql(int maxCount)
    {
        return SqlSelectNextTriggerToAcquire + " LIMIT " + maxCount;
    }

    protected override string GetSelectNextTriggerToAcquireWithExecutionGroupSql(int maxCount)
    {
        return SqlSelectNextTriggerToAcquireWithExecutionGroup + " LIMIT " + maxCount;
    }

    protected override string GetSelectNextTriggerToAcquireWithPreferredNodeSql(int maxCount)
    {
        return SqlSelectNextTriggerToAcquireWithPreferredNode + " LIMIT " + maxCount;
    }

    protected override string GetSelectNextTriggerToAcquireWithPreferredNodeOnlySql(int maxCount)
    {
        return SqlSelectNextTriggerToAcquireWithPreferredNodeOnly + " LIMIT " + maxCount;
    }

    protected override Task<byte[]?> ReadBytesFromBlob(IDataReader dr, int colIndex, CancellationToken cancellationToken)
    {
#if !NETFRAMEWORK
        if (dr.GetType().Namespace == "Microsoft.Data.Sqlite")
        {
            if (dr.IsDBNull(colIndex))
            {
                return Task.FromResult<byte[]?>(null);
            }

            // workaround for GetBytes not being implemented
            if (getFieldValueMethod == null)
            {
                var method = dr.GetType().GetMethod("GetFieldValue");
                getFieldValueMethod = method!.MakeGenericMethod(typeof(byte[]));
            }

            var value = getFieldValueMethod.Invoke(dr, new object[] {colIndex});
            var byteArray = (byte[]?) value;
            return Task.FromResult(byteArray);
        }
#endif
        return base.ReadBytesFromBlob(dr, colIndex, cancellationToken);
    }

    protected override string GetSelectNextMisfiredTriggersInStateToAcquireSql(int count)
    {
        if (count != -1)
        {
            return SqlSelectHasMisfiredTriggersInState + " LIMIT " + count;
        }
        return base.GetSelectNextMisfiredTriggersInStateToAcquireSql(count);
    }

    /// <summary>
    /// Makes sure that the transaction has SQLite's write lock, waiting for a transaction that has it as long as
    /// the command timeout allows.
    /// </summary>
    /// <remarks>
    /// For a transaction the application began, which has the lock already unless it is a deferred one. A deferred
    /// one gets it here, before the operation reads anything: a transaction that has read keeps a writer from
    /// committing, and would then wait for that writer's lock.
    /// </remarks>
    internal async Task TakeWriteLock(ConnectionAndTransactionHolder conn, CancellationToken cancellationToken)
    {
        try
        {
            using DbCommand cmd = PrepareCommand(conn, ReplaceTablePrefix(sqlTakeWriteLock));
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new LockException("Failure obtaining SQLite's write lock in the enlisted transaction: " + e.Message, e);
        }
    }
}