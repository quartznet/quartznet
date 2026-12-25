---
title: Support another database
description: Teach the database store the SQL of a database that Quartz has no support for.
moved_from: [/how-tos/dialect-delegate/]
---

Derive from `StdAdoDelegate` and override only what your database does differently:

<!-- snippet: sample_extend_database_delegate -->
```csharp
public sealed class AcmeDatabaseDelegate : StdAdoDelegate
{
    protected override string SchemaResourceName => "MyCompany.Quartz.acme.sql";

    protected override SqlRowLimit GetRowLimit(int count)
    {
        return SqlRowLimit.AtStatementEnd("LIMIT", count);
    }
}
```
<!-- endSnippet -->

Then register it with a driver:

<!-- snippet: sample_extend_database_register -->
```csharp title="Program.cs"
builder.AddQuartz(q => q.UsePersistentStore(store =>
{
    store.UseDriverDelegate<AcmeDatabaseDelegate>(); // before the database
    store.UseGenericDatabase(factory, connectionString, metadata);
}));
```
<!-- endSnippet -->

:::caution[The delegate comes first]
The first delegate wins, and every `Use…` method for a database brings its own. After such a method, `UseDriverDelegate` is ignored.
:::

You need three things:

1. **A delegate**, for the SQL. This page is about it.
2. **A driver**, for the connections. [Use another driver](../stores/drivers.md) explains `DbMetadata`.
3. **The tables.** See [Create the tables](#schema).

If only the driver is different and the SQL is that of a supported database, register the delegate that Quartz has for it, such as `PostgreSQLDelegate`.

## What to override {#members}

| Member | Override it when |
|---|---|
| `GetRowLimit` | Always, if you can. Without it, Quartz reads every waiting trigger to find the next few |
| `ApplyPaging`, `AddPagingParameters` | `OFFSET … ROWS FETCH NEXT … ROWS ONLY` is not understood |
| `GetDbBooleanValue`, `GetBooleanFromDbValue` | There is no boolean column type |
| `AddCommandParameter` | The driver needs a type or a size for each parameter |
| `GetSelectNextTriggerToAcquireSql`, `GetSelectMisfiredTriggersToRecoverSql`, `GetCountMisfiredTriggersInStateSql` | A query needs an index hint |
| `AdditionalLikeWildcards` | `LIKE` has more wildcards than `%` and `_` |
| `SchemaResourceName` | `ProvisionSchema()` should create your tables |

### Limit rows

`SqlRowLimit` puts the limit where your database expects it:

| Your SQL | Return |
|---|---|
| `SELECT … LIMIT 10` | `SqlRowLimit.AtStatementEnd("LIMIT", count)` |
| `SELECT TOP 10 …` | `SqlRowLimit.InProjection("TOP", count)` |
| `SELECT * FROM (…) WHERE rownum <= 10` | `SqlRowLimit.InEnclosingSelect("rownum", count)` |

### Page through results {#paging}

<!-- snippet: sample_extend_database_paging -->
```csharp
protected override string ApplyPaging(string sql, bool takeLimited)
{
    string limit = takeLimited ? "@" + AdoConstants.ParameterPageTake : "-1";
    return $"{sql} LIMIT {limit} OFFSET @{AdoConstants.ParameterPageSkip}";
}

protected override void AddPagingParameters(
    DbCommand cmd,
    int skip,
    int take,
    bool takeLimited)
{
    // in the order in which the SQL names them
    if (takeLimited)
    {
        AddCommandParameter(cmd, AdoConstants.ParameterPageTake, take);
    }

    AddCommandParameter(cmd, AdoConstants.ParameterPageSkip, skip);
}
```
<!-- endSnippet -->

- `takeLimited` is `false` when the caller wants all rows. SQLite then takes `LIMIT -1`. MySQL needs its largest number instead.
- `take` is one more than the page size. Quartz uses the extra row to see whether there is another page.

### Convert booleans {#booleans}

Both directions must agree:

<!-- snippet: sample_extend_database_booleans -->
```csharp
public override object GetDbBooleanValue(bool booleanValue)
{
    return booleanValue ? 1 : 0;
}

public override bool GetBooleanFromDbValue(object columnValue)
{
    return Convert.ToInt32(columnValue) == 1;
}
```
<!-- endSnippet -->

### Change another statement {#statements}

Every method that runs a statement is virtual. Override the method, and either call `base` or write the statement yourself:

- Take table and column names from `AdoConstants`. The SQL of Quartz itself is not public.
- `{0}` stands for the table prefix. In a statement of your own, replace it with `ReplaceTablePrefix`.
- Filter every statement by `SchedulerName`, because several schedulers can share the tables.
- To add an index hint, change the text that `base.GetSelectNextTriggerToAcquireSql(shape)` returns, and leave its limit alone.

How times and durations are stored cannot be changed: UTC ticks and milliseconds, in number columns.

## Create the tables {#schema}

Copy the closest script from [`database/tables`](https://github.com/quartznet/quartznet/tree/main/database/tables), and adjust the column types. Run it before the first start.

:::caution
These scripts first drop existing Quartz tables. Remove that part from your copy.
:::

To let `ProvisionSchema()` create the tables, embed the script in your assembly:

1. Write `{0}` in place of the table prefix `QRTZ_`.
2. Put a line with only `--;;` between two statements.
3. Remove everything that drops something. The script may only create.
4. Embed it: `<EmbeddedResource Include="acme.sql" />`.
5. Return its name from `SchemaResourceName`: the root namespace, the folders and the file name, joined with dots.

Without the name, `ProvisionSchema()` fails and tells you so. A delegate that derives from a built-in one uses the script of that one.

## Fire without the lock {#fire-on-acquire}

A delegate of your own is correct from the start, but slower in a cluster. Each round takes the lock of the whole cluster, and each trigger is fired with statements of its own. The delegates in Quartz do [neither](../operations/locking.md) (4.6 and later).

To get the same, override `SupportsFireOnAcquire` and return `true`. First check your overrides:

- `ApplyTriggerFired` calls `base`, or handles `TriggerFiredUpdate.FiredOnAcquire`.
- You do not override `UpdateTriggerStateFromOtherStateWithNextFireTime`, `InsertFiredTrigger`, `SelectTriggerHeader` or `SelectJobDetail`. Rounds use other methods instead of these.

One more difference stays: a server that waits for a [pinned](../operations/node-affinity.md) trigger of a serial job finds it only after `IdleWaitTime`.

## Use services {#initialize}

The container creates the delegate, so its constructor can take services, such as a logger. To create it yourself, pass a function to `UseDriverDelegate`.

The scheduler's name, the instance id and the table prefix are known only later. Override `Initialize` if you need them, and call `base.Initialize(context)` first.

:::tip
Do not implement `IDriverDelegate` from nothing. It has over a hundred members, and nearly all of them are the same for every database.
:::

## Next

- [Database drivers and connections](../stores/drivers.md)
- [Store a custom trigger type](trigger-type.md)
- [Tables and indexes](../stores/schema.md)
