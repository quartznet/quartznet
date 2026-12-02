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

using Microsoft.Data.Sqlite;

namespace Quartz.Tests.Unit.Configuration;

/// <summary>
/// A SQLite data source that counts the connections it hands out and says whether it was disposed.
/// </summary>
/// <remarks>
/// What the cases that register one ask is whose it is: a data source the application's container created
/// is the application's, so a container Quartz built beside it may use it and must never dispose it.
/// Register it through a factory, so the application's container is the one that created it — an instance
/// registration is disposed by nobody, which would leave nothing for a wrong owner to dispose.
/// </remarks>
internal sealed class RecordingDataSource : DbDataSource
{
    private readonly string connectionString;
    private int connectionsCreated;
    private volatile bool disposed;

    public RecordingDataSource(string connectionString)
    {
        // Refused here rather than at the first connection: SQLite opens a temporary database for an empty
        // connection string, and a case that read the wrong settings would fail far from the cause.
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        this.connectionString = connectionString;
    }

    public override string ConnectionString => connectionString;

    /// <summary>How many connections this data source has handed out.</summary>
    public int ConnectionsCreated => Volatile.Read(ref connectionsCreated);

    /// <summary>Whether anything disposed this data source.</summary>
    public bool Disposed => disposed;

    protected override DbConnection CreateDbConnection()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        Interlocked.Increment(ref connectionsCreated);
        return new SqliteConnection(connectionString);
    }

    protected override void Dispose(bool disposing)
    {
        // Whichever way it came: DisposeAsync ends in Dispose(false), and a container disposes asynchronously.
        disposed = true;
        base.Dispose(disposing);
    }
}
