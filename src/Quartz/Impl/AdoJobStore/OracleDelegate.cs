#region License

/*
 * Copyright 2009- Marko Lahma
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

namespace Quartz.Impl.AdoJobStore;

/// <summary>
/// This is a driver delegate for the Oracle database.
/// </summary>
/// <author>Marko Lahma</author>
public class OracleDelegate : StdAdoDelegate
{
    /// <inheritdoc />
    protected override string? SchemaResourceName => "Quartz.Impl.AdoJobStore.Schema.create_oracle.sql";

    /// <summary>
    /// Oracle limits rows from an enclosing select: <c>SELECT * FROM (…) WHERE rownum &lt;= n</c>.
    /// </summary>
    protected override SqlRowLimit GetRowLimit(int count) => SqlRowLimit.InEnclosingSelect("rownum", count);

    /// <summary>
    /// Oracle divides a <c>NUMBER</c> exactly, so the run statistics floor the quotient that names a bucket.
    /// </summary>
    internal override string HistoryStatisticsBucketExpression => StdAdoConstants.SqlStatisticsBucketByFloor;

    /// <summary>
    /// Oracle has <c>PERCENTILE_CONT</c> as an aggregate, so the run statistics' percentiles are the
    /// database's.
    /// </summary>
    internal override bool HistoryHasPercentileAggregate => true;

    /// <summary>
    /// The widths <c>create_oracle.sql</c> declares, which <c>VARCHAR2</c> counts in bytes under the
    /// default <c>BYTE</c> length semantics. Each is four times the column's length in characters, and
    /// UTF-8 takes at most three bytes per UTF-16 code unit, so on this schema the byte cut never binds.
    /// </summary>
    internal override int? TextColumnByteWidth(string column) => column switch
    {
        AdoConstants.ColumnPauseReason => 1000,
        AdoConstants.ColumnPausedBy => 800,
        AdoConstants.ColumnRequestedBy => 800,
        AdoConstants.ColumnProgressMessage => 1000,
        AdoConstants.ColumnErrorMessage => 4000,
        AdoConstants.ColumnSummary => 4000,
        AdoConstants.ColumnLastSummary => 4000,
        AdoConstants.ColumnLastFailureMessage => 4000,
        _ => null,
    };

    /// <summary>
    /// Gets the db presentation for boolean value. For Oracle we use true/false of "1"/"0".
    /// </summary>
    /// <param name="booleanValue">Value to map to database.</param>
    public override object GetDbBooleanValue(bool booleanValue)
    {
        return booleanValue ? "1" : "0";
    }

    /// <inheritdoc />
    public override bool GetBooleanFromDbValue(object columnValue)
    {
        // we store things as string in oracle with 1/0 as value
        if (columnValue is not null && columnValue != DBNull.Value)
        {
            return Convert.ToInt32(columnValue) == 1;
        }

        Throw.ArgumentException("Value must be non-null.");
        return false;
    }
}
