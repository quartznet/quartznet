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

using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using Quartz.Impl.AdoJobStore.Common;
using Quartz.Impl.Matchers;
using Quartz.Logging;
using Quartz.Spi;
using Quartz.Util;

namespace Quartz.Impl.AdoJobStore;

/// <summary>
/// This is meant to be an abstract base class for most, if not all, <see cref="IDriverDelegate" />
/// implementations. Subclasses should override only those methods that need
/// special handling for the DBMS driver in question.
/// </summary>
public partial class StdAdoDelegate : StdAdoConstants, IDriverDelegate, IDbAccessor, INextVersionDelegate
{
    // Shared with the strings-mode reader, which reads a map naming either typed, as it is written.
    private const string FileScanListenerName = StoredProperties.FileScanListenerName;
    private const string DirectoryScanListenerName = StoredProperties.DirectoryScanListenerName;

    private static readonly char[] SqlLikeWildcardCharacters = { SqlLikeEscapeCharacter, '%', '_' };

    private ILog logger = null!;
    private string tablePrefix = DefaultTablePrefix;
    private string instanceId = null!;
    private string schedName = null!;
    private bool useProperties;
    private int jobDataReadAsStringsReported;
    private ITypeLoadHelper typeLoadHelper = null!;
    private AdoUtil adoUtil = null!;
    private readonly List<ITriggerPersistenceDelegate> triggerPersistenceDelegates = new List<ITriggerPersistenceDelegate>();
    private string schedNameLiteral = null!;
    private IObjectSerializer objectSerializer = null!;
    private readonly ConcurrentDictionary<string, string> cachedQueries = new();

    protected IDbProvider DbProvider { get; private set; } = null!;

    /// <summary>
    /// Initializes the driver delegate.
    /// </summary>
    public virtual void Initialize(DelegateInitializationArgs args)
    {
        logger = LogProvider.GetLogger(GetType());
        tablePrefix = args.TablePrefix;
        schedName = args.InstanceName;
        instanceId = args.InstanceId;
        DbProvider = args.DbProvider;
        typeLoadHelper = args.TypeLoadHelper;
        useProperties = args.UseProperties;
        adoUtil = new AdoUtil(args.DbProvider)
        {
            CommandTimeout = args.CommandTimeout
        };
        objectSerializer = args.ObjectSerializer!;

        AddDefaultTriggerPersistenceDelegates();

        if (!string.IsNullOrEmpty(args.InitString))
        {
            string[] settings = args.InitString!.Split('\\', '|');

            foreach (string setting in settings)
            {
                var index = setting.IndexOf('=');
                if (index == -1 || index == setting.Length - 1)
                {
                    continue;
                }

                string name = setting.Substring(0, index).Trim();
                string value = setting.Substring(index + 1).Trim();

                if (string.IsNullOrEmpty(value))
                {
                    continue;
                }

                // we support old *Classes and new *Types, latter has better support for assembly qualified names
                if (name.Equals("triggerPersistenceDelegateClasses") || name.Equals("triggerPersistenceDelegateTypes"))
                {
                    var separator = ',';
                    if (value.IndexOf(';') != -1 || name.Equals("triggerPersistenceDelegateTypes"))
                    {
                        // use separator that allows assembly qualified names
                        separator = ';';
                    }

                    string[] trigDelegates = value.Split(separator);

                    foreach (string triggerTypeName in trigDelegates)
                    {
                        var typeName = triggerTypeName.Trim();

                        if (string.IsNullOrEmpty(typeName))
                        {
                            continue;
                        }

                        try
                        {
                            Type trigDelClass = typeLoadHelper.LoadType(typeName)!;
                            AddTriggerPersistenceDelegate((ITriggerPersistenceDelegate) Activator.CreateInstance(trigDelClass)!);
                        }
                        catch (Exception e)
                        {
                            throw new NoSuchDelegateException("Error instantiating TriggerPersistenceDelegate of type: " + triggerTypeName, e);
                        }
                    }
                }
                else
                {
                    throw new NoSuchDelegateException("Unknown setting: '" + name + "'");
                }
            }
        }
    }

    protected virtual void AddDefaultTriggerPersistenceDelegates()
    {
        AddTriggerPersistenceDelegate(new SimpleTriggerPersistenceDelegate());
        AddTriggerPersistenceDelegate(new CronTriggerPersistenceDelegate());
        AddTriggerPersistenceDelegate(new CalendarIntervalTriggerPersistenceDelegate());
        AddTriggerPersistenceDelegate(new DailyTimeIntervalTriggerPersistenceDelegate());
        AddTriggerPersistenceDelegate(new RecurrenceTriggerPersistenceDelegate());
    }

    protected virtual bool CanUseProperties => useProperties;

    //---------------------------------------------------------------------------
    // startup / recovery
    //---------------------------------------------------------------------------

    /// <summary>
    /// Clear (delete!) all scheduling data - all <see cref="IJob"/>s, <see cref="ITrigger" />s
    /// <see cref="ICalendar" />s.
    /// </summary>
    /// <remarks>
    /// </remarks>
    public virtual async Task ClearData(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default)
    {
        DbCommand ps = PrepareCommand(conn, ReplaceTablePrefix(SqlDeleteAllSimpleTriggers));
        AddCommandParameter(ps, "schedulerName", schedName);
        await ps.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        ps = PrepareCommand(conn, ReplaceTablePrefix(SqlDeleteAllSimpropTriggers));
        AddCommandParameter(ps, "schedulerName", schedName);
        await ps.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        ps = PrepareCommand(conn, ReplaceTablePrefix(SqlDeleteAllCronTriggers));
        AddCommandParameter(ps, "schedulerName", schedName);
        await ps.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        ps = PrepareCommand(conn, ReplaceTablePrefix(SqlDeleteAllBlobTriggers));
        AddCommandParameter(ps, "schedulerName", schedName);
        await ps.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        ps = PrepareCommand(conn, ReplaceTablePrefix(SqlDeleteAllTriggers));
        AddCommandParameter(ps, "schedulerName", schedName);
        await ps.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        ps = PrepareCommand(conn, ReplaceTablePrefix(SqlDeleteAllJobDetails));
        AddCommandParameter(ps, "schedulerName", schedName);
        await ps.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        ps = PrepareCommand(conn, ReplaceTablePrefix(SqlDeleteAllCalendars));
        AddCommandParameter(ps, "schedulerName", schedName);
        await ps.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        ps = PrepareCommand(conn, ReplaceTablePrefix(SqlDeleteAllPausedTriggerGrps));
        AddCommandParameter(ps, "schedulerName", schedName);
        await ps.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        ps = PrepareCommand(conn, ReplaceTablePrefix(SqlDeleteFiredTriggers));
        AddCommandParameter(ps, "schedulerName", schedName);
        ps.ExecuteNonQuery();
    }

    //---------------------------------------------------------------------------
    // jobs
    //---------------------------------------------------------------------------

    /// <summary>
    /// Gets the db presentation for boolean value. Subclasses can overwrite this behaviour.
    /// </summary>
    /// <param name="booleanValue">Value to map to database.</param>
    /// <returns></returns>
    public virtual object GetDbBooleanValue(bool booleanValue)
    {
        // works nicely for databases we have currently supported
        return booleanValue;
    }

    /// <summary>
    /// Gets the boolean value from db presentation. Subclasses can overwrite this behaviour.
    /// </summary>
    /// <param name="columnValue">Value to map from database.</param>
    /// <returns></returns>
    public virtual bool GetBooleanFromDbValue(object columnValue)
    {
        if (columnValue != null && columnValue != DBNull.Value)
        {
            return Convert.ToBoolean(columnValue);
        }

        throw new ArgumentException("Value must be non-null.");
    }

    /// <summary>
    /// Gets the db presentation for date/time value. Subclasses can overwrite this behaviour.
    /// </summary>
    /// <param name="dateTimeValue">Value to map to database.</param>
    /// <returns></returns>
    public virtual object? GetDbDateTimeValue(DateTimeOffset? dateTimeValue)
    {
        return dateTimeValue?.UtcTicks;
    }

    /// <summary>
    /// Gets the date/time value from db presentation. Subclasses can overwrite this behaviour.
    /// </summary>
    /// <param name="columnValue">Value to map from database.</param>
    /// <returns></returns>
    public virtual DateTimeOffset? GetDateTimeFromDbValue(object columnValue)
    {
        if (columnValue != null && columnValue != DBNull.Value)
        {
            var ticks = Convert.ToInt64(columnValue, CultureInfo.CurrentCulture);
            if (ticks > 0)
            {
                return new DateTimeOffset(ticks, TimeSpan.Zero);
            }
        }
        return null;
    }

    /// <summary>
    /// Gets the db presentation for time span value. Subclasses can overwrite this behaviour.
    /// </summary>
    /// <param name="timeSpanValue">Value to map to database.</param>
    /// <returns></returns>
    public virtual object? GetDbTimeSpanValue(TimeSpan? timeSpanValue)
    {
        // Whole milliseconds is the whole of the format, so a value carrying anything finer is a value
        // this cannot store. Refused rather than truncated: the callers that know which trigger and
        // which column it belongs to check first and say so (AdoJobStoreUtil.RequireStorableDuration),
        // and this catches whatever they do not cover (#3673).
        if (timeSpanValue is { } value && value.Ticks % TimeSpan.TicksPerMillisecond != 0)
        {
            string message = FormattableString.Invariant(
                $"{value:c} cannot be stored: this store keeps durations as whole milliseconds, so it would be written as {(long) value.TotalMilliseconds} ms and read back as a different value.");

            throw new ArgumentException(message, nameof(timeSpanValue));
        }

        return timeSpanValue != null ? (long?) timeSpanValue.Value.TotalMilliseconds : null;
    }

    /// <summary>
    /// Gets the time span value from db presentation. Subclasses can overwrite this behaviour.
    /// </summary>
    /// <param name="columnValue">Value to map from database.</param>
    /// <returns></returns>
    public virtual TimeSpan? GetTimeSpanFromDbValue(object columnValue)
    {
        if (columnValue != null && columnValue != DBNull.Value)
        {
            var millis = Convert.ToInt64(columnValue, CultureInfo.CurrentCulture);
            if (millis > 0)
            {
                return TimeSpan.FromMilliseconds(millis);
            }
        }

        return null;
    }

    private Task<IDictionary?> ReadMapFromReader(DbDataReader rs, int colIndex)
    {
        var isDbNullTask = rs.IsDBNullAsync(colIndex);
        if (isDbNullTask.IsCompleted && isDbNullTask.Result)
        {
            return Task.FromResult<IDictionary?>(null);
        }

        return Awaited(isDbNullTask);

        async Task<IDictionary?> Awaited(Task<bool> isDbNull)
        {
            if (await isDbNull.ConfigureAwait(false))
            {
                return null;
            }

            if (CanUseProperties)
            {
                try
                {
                    var properties = await GetMapFromProperties(rs, colIndex).ConfigureAwait(false);
                    return properties;
                }
                catch (InvalidCastException)
                {
                    // old data from user error or XML scheduling plugin data
                    try
                    {
                        return await GetObjectFromBlob<IDictionary>(rs, colIndex).ConfigureAwait(false);
                    }
                    catch
                    {
                    }

                    // throw original exception
                    throw;
                }
            }
            try
            {
                return await GetObjectFromBlob<IDictionary>(rs, colIndex).ConfigureAwait(false);
            }
            catch (InvalidCastException)
            {
                // old data from user error?
                try
                {
                    // we use this then
                    return await GetMapFromProperties(rs, colIndex).ConfigureAwait(false);
                }
                catch
                {
                }

                // throw original exception
                throw;
            }
        }
    }

    /// <summary>
    /// Build dictionary from serialized NameValueCollection.
    /// </summary>
    private async Task<IDictionary?> GetMapFromProperties(DbDataReader rs, int idx)
    {
        NameValueCollection? properties = await GetJobDataFromBlob<NameValueCollection>(rs, idx).ConfigureAwait(false);
        if (properties == null)
        {
            return null;
        }

        if (properties is StoredProperties stored)
        {
            // A map that names a scan listener was written typed whatever the setting (SerializeJobData),
            // and the reader answered it typed: the read mirrors the write.
            if (stored.TypedMap is { } typed)
            {
                return typed;
            }

            // Any other number or boolean in a map read as strings was written by a process with the
            // setting off (#4582). It is read as its string, and that is said once per store, not per read.
            if (stored.FirstConvertedKey is { } convertedKey && Interlocked.Exchange(ref jobDataReadAsStringsReported, 1) == 0)
            {
                logger.Warn(
                    $"A job data map read as strings (UseProperties, quartz.jobStore.useProperties) holds entry '{convertedKey}' as a number or a boolean, " +
                    "which only a process with the setting off writes; it is read as its string. " +
                    "Every process over one store has to agree on the setting. Said once.");
            }
        }

        IDictionary map = ConvertFromProperty(properties);
        return map;
    }

    /// <summary>
    /// Select all of the jobs contained in a given group.
    /// </summary>
    /// <param name="conn">The DB Connection.</param>
    /// <param name="matcher"></param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>An array of <see cref="String" /> job names.</returns>
    public virtual async Task<IReadOnlyCollection<JobKey>> SelectJobsInGroup(
        ConnectionAndTransactionHolder conn,
        GroupMatcher<JobKey> matcher,
        CancellationToken cancellationToken = default)
    {
        var (sql, parameter) = MatchGroup(matcher, SqlSelectJobsInGroup, SqlSelectJobsInGroupLike);

        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(sql));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "jobGroup", parameter);

        using var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var list = new HashSet<JobKey>();
        while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new JobKey(rs.GetString(0), rs.GetString(1)));
        }
        return list;
    }

    /// <summary>
    /// Picks the statement a group matcher should run and the value to bind for it: an equality
    /// matcher gets the '=' form, everything else the LIKE form over the pattern the matcher
    /// translates to.
    /// </summary>
    /// <remarks>
    /// The equality form is not merely a shortcut — LIKE would treat a group whose name contains
    /// '%' or '_' as a pattern, and it cannot use an index the way '=' can.
    /// </remarks>
    protected (string Sql, string Parameter) MatchGroup<T>(
        GroupMatcher<T> matcher,
        string equalsSql,
        string likeSql) where T : Key<T>
    {
        return IsMatcherEquals(matcher)
            ? (equalsSql, ToSqlEqualsClause(matcher))
            : (likeSql, ToSqlLikeClause(matcher));
    }

    protected bool IsMatcherEquals<T>(GroupMatcher<T> matcher) where T : Key<T>
    {
        return matcher.CompareWithOperator.Equals(StringOperator.Equality);
    }

    protected string ToSqlEqualsClause<T>(GroupMatcher<T> matcher) where T : Key<T>
    {
        return matcher.CompareToValue;
    }

    /// <summary>
    /// Translates a group matcher into a LIKE pattern.
    /// </summary>
    /// <remarks>
    /// The matcher's own text is a literal, so its wildcard characters are escaped with
    /// <see cref="StdAdoConstants.SqlLikeEscapeCharacter" />; the statements this feeds all name that
    /// character in an ESCAPE clause. Only the '%' this method adds itself stays a wildcard, so a
    /// group literally named "50%" is found by an exact match and by a "starts with 50" one, and not
    /// by a "starts with 5" one.
    /// </remarks>
    protected virtual string ToSqlLikeClause<T>(GroupMatcher<T> matcher) where T : Key<T>
    {
        if (StringOperator.Anything.Equals(matcher.CompareWithOperator))
        {
            return "%";
        }

        string value = EscapeSqlLikeWildcards(matcher.CompareToValue, AdditionalLikeWildcards);

        if (StringOperator.Equality.Equals(matcher.CompareWithOperator))
        {
            return value;
        }

        if (StringOperator.Contains.Equals(matcher.CompareWithOperator))
        {
            return "%" + value + "%";
        }

        if (StringOperator.EndsWith.Equals(matcher.CompareWithOperator))
        {
            return "%" + value;
        }

        if (StringOperator.StartsWith.Equals(matcher.CompareWithOperator))
        {
            return value + "%";
        }

        throw new ArgumentOutOfRangeException("Don't know how to translate " + matcher.CompareWithOperator + " into SQL");
    }

    /// <summary>
    /// The characters this dialect treats as <c>LIKE</c> wildcards beyond <c>%</c> and <c>_</c>, which
    /// every dialect has. Empty for all but the T-SQL family.
    /// </summary>
    /// <remarks>
    /// SQL Server and Sybase read <c>[</c> as the start of a character class, so a group matcher value
    /// containing one matches by class there and literally everywhere else. It cannot be escaped
    /// unconditionally: the standard says an escape character must be followed by a wildcard or
    /// itself, and PostgreSQL enforces that, so <c>![</c> is an error on a dialect where <c>[</c> is not
    /// a wildcard. Internal on 3.x so that the public surface stays where it is.
    /// </remarks>
    internal virtual string AdditionalLikeWildcards => "";

    /// <summary>
    /// Escapes the LIKE wildcards '%' and '_', and
    /// <see cref="StdAdoConstants.SqlLikeEscapeCharacter" /> itself, so that the value matches
    /// literally.
    /// </summary>
    protected static string EscapeSqlLikeWildcards(string value)
    {
        return EscapeSqlLikeWildcards(value, additionalWildcards: "");
    }

    /// <summary>
    /// Escapes the LIKE wildcards '%' and '_', the escape character '!' itself, and any character of
    /// <paramref name="additionalWildcards" />, so that the value matches literally.
    /// </summary>
    /// <param name="value">The text to match literally.</param>
    /// <param name="additionalWildcards">
    /// What else the dialect reads as a wildcard — see <see cref="AdditionalLikeWildcards" />.
    /// </param>
    internal static string EscapeSqlLikeWildcards(string value, string additionalWildcards)
    {
        if (value.IndexOfAny(SqlLikeWildcardCharacters) < 0
            && (additionalWildcards.Length == 0 || value.IndexOfAny(additionalWildcards.ToCharArray()) < 0))
        {
            return value;
        }

        var builder = new StringBuilder(value.Length + 8);
        foreach (char c in value)
        {
            if (c == SqlLikeEscapeCharacter || c == '%' || c == '_' || additionalWildcards.IndexOf(c) >= 0)
            {
                builder.Append(SqlLikeEscapeCharacter);
            }

            builder.Append(c);
        }

        return builder.ToString();
    }

    //---------------------------------------------------------------------------
    // triggers
    //---------------------------------------------------------------------------

    //---------------------------------------------------------------------------
    // calendars
    //---------------------------------------------------------------------------

    //---------------------------------------------------------------------------
    // trigger firing
    //---------------------------------------------------------------------------

    //---------------------------------------------------------------------------
    // protected methods that can be overridden by subclasses
    //---------------------------------------------------------------------------

    /// <summary>
    /// Replace the table prefix in a query by replacing any occurrences of
    /// "{0}" with the table prefix.
    /// </summary>
    /// <param name="query">The unsubstituted query</param>
    /// <returns>The query, with proper table prefix substituted</returns>
    protected string ReplaceTablePrefix(string query)
    {
        return cachedQueries.GetOrAdd(query, q => AdoJobStoreUtil.ReplaceTablePrefix(q, tablePrefix));
    }

    [Obsolete("Scheduler name is now added to queries as a parameter")]
    protected string SchedulerNameLiteral
    {
        get
        {
            if (schedNameLiteral == null)
            {
                schedNameLiteral = "'" + schedName + "'";
            }
            return schedNameLiteral;
        }
    }

    /// <summary>
    /// Create a serialized <see langword="byte[]"/> version of an Object.
    /// </summary>
    /// <param name="obj">the object to serialize</param>
    /// <returns>Serialized object as byte array.</returns>
    protected virtual byte[]? SerializeObject(object? obj)
    {
        byte[]? retValue = null;
        if (obj != null)
        {
            retValue = objectSerializer.Serialize(obj);
        }
        return retValue;
    }

    protected object? GetKeyOfNonSerializableValue(IDictionary data)
    {
        foreach (var o in data)
        {
            var entry = (DictionaryEntry) o!;
            try
            {
                SerializeObject(entry.Value);
            }
            catch (Exception)
            {
                return entry.Key;
            }
        }

        // As long as it is true that the Map was not serializable, we should
        // not hit this case.
        return null;
    }

    private byte[]? SerializeProperties(JobDataMap data)
    {
        byte[]? retValue = null;
        if (data.Count > 0)
        {
            NameValueCollection properties = ConvertToProperty(data.WrappedMap);
            retValue = SerializeObject(properties);
        }

        return retValue;
    }

    /// <summary>
    /// Convert the JobDataMap into a list of properties.
    /// </summary>
    protected virtual IDictionary ConvertFromProperty(NameValueCollection properties)
    {
        var data = new Dictionary<string, string?>();
        foreach (var key in properties.AllKeys)
        {
            data[key!] = properties[key];
        }

        return data;
    }

    /// <summary>
    /// Convert the JobDataMap into a list of properties.
    /// </summary>
    protected virtual NameValueCollection ConvertToProperty(IDictionary<string, object> data)
    {
        NameValueCollection properties = new NameValueCollection();
        foreach (KeyValuePair<string, object> entry in data)
        {
            string key = entry.Key;
            object val = entry.Value ?? string.Empty;

            if (!(val is string))
            {
                throw new IOException("JobDataMap values must be strings " +
                                      "when the 'useProperties' property is set. " +
                                      " Key of offending value: " + key);
            }
            properties[key] = (string) val;
        }
        return properties;
    }

    /// <summary>
    /// This method should be overridden by any delegate subclasses that need
    /// special handling for BLOBs. The default implementation uses standard
    /// ADO.NET operations.
    /// </summary>
    /// <param name="rs">The data reader, already queued to the correct row.</param>
    /// <param name="colIndex">The column index for the BLOB.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>The deserialized object from the DataReader BLOB.</returns>
    protected virtual async Task<T?> GetObjectFromBlob<T>(
        DbDataReader rs,
        int colIndex,
        CancellationToken cancellationToken = default) where T : class
    {
        T? obj = null;

        byte[]? data = await ReadBytesFromBlob(rs, colIndex, cancellationToken).ConfigureAwait(false);
        if (data != null && data.Length > 0)
        {
            obj = objectSerializer.DeSerialize<T>(data);
        }
        return obj;
    }

    protected virtual Task<byte[]?> ReadBytesFromBlob(
        IDataReader dr,
        int colIndex,
        CancellationToken cancellationToken)
    {
        if (dr.IsDBNull(colIndex))
        {
            return Task.FromResult<byte[]?>(null);
        }

        // If you pass a buffer that is null, GetBytes returns the length of the entire field in bytes, not the remaining size based on the buffer offset parameter.
        var length = dr.GetBytes(colIndex, 0, null!, 0, int.MaxValue);
        byte[] outbyte = new byte[length];
        dr.GetBytes(colIndex, 0, outbyte, 0, outbyte.Length);
        return Task.FromResult<byte[]?>(outbyte);
    }

    public virtual DbCommand PrepareCommand(ConnectionAndTransactionHolder cth, string commandText)
    {
        return adoUtil.PrepareCommand(cth, commandText);
    }

    public virtual void AddCommandParameter(
        DbCommand cmd,
        string paramName,
        object? paramValue,
        Enum? dataType = null,
        int? size = null)
    {
        adoUtil.AddCommandParameter(cmd, paramName, paramValue, dataType, size);
    }

    /// <summary>
    /// Validates the persistence schema and returns the number of validates objects.
    /// </summary>
    public virtual async Task<int> ValidateSchema(ConnectionAndTransactionHolder conn, CancellationToken cancellationToken)
    {
        // WHERE 1 = 0 is a syntax every dialect takes and a plan every one of them answers without
        // reading a row: what is being asked is whether the table resolves, not what is in it. A probe
        // that read the table waited behind any row another node held locked, and on a clustered SQL
        // Server without READ_COMMITTED_SNAPSHOT it timed out and refused to start a node whose schema
        // was complete (#4609).
        foreach (var tableName in AllTableNames)
        {
            var targetTable = $"{tablePrefix}{tableName}";
            var sql = $"SELECT 1 FROM {targetTable} WHERE 1 = 0";

            try
            {
                using var cmd = PrepareCommand(conn, sql);
                await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                throw new JobPersistenceException($"Unable to query against table {targetTable}: " + ex.Message, ex);
            }
        }

        return AllTableNames.Length;
    }
}