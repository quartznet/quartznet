---
title: Schedule in your own transaction
description: Save your data and schedule the job that uses it in one transaction.
---

By default the store commits each scheduling call by itself. If your own save then fails, the job runs anyway. Let the store use your transaction, and both are saved or neither is.

Turn it on:

<!-- snippet: sample_stores_transactions_accept -->
```csharp
builder.AddQuartz(q => q.UsePersistentStore(store =>
{
    store.UsePostgres(connectionString);
    store.ConfigureStore(options => options.AcceptEnlistedTransactions = true);
}));
```
<!-- endSnippet -->

Then hand your transaction to the scheduler. This uses EF Core, but any `DbTransaction` works:

<!-- snippet: sample_stores_transactions_ef_core -->
```csharp
public sealed class PlaceOrder(OrdersDbContext db, IScheduler scheduler)
{
    public async Task Execute(Order order, CancellationToken cancellationToken)
    {
        await using IDbContextTransaction transaction =
            await db.Database.BeginTransactionAsync(cancellationToken);

        db.Orders.Add(order);
        await db.SaveChangesAsync(cancellationToken);

        using (scheduler.EnlistTransaction(transaction.GetDbTransaction()))
        {
            await scheduler.ScheduleJob<SendReceipt, Guid>(
                order.Id,
                TimeSpan.FromMinutes(5),
                cancellationToken: cancellationToken);

            await transaction.CommitAsync(cancellationToken);
        }
    }
}
```
<!-- endSnippet -->

The connection must point at the database that holds the Quartz tables.

## Rules

- **Commit inside the `using` block.** When the block ends, the scheduler looks for new triggers, and it must be able to see yours.
- **Call [](api:Quartz.SchedulerEnlistmentExtensions.EnlistTransaction) in the same method as the scheduler calls**, or in one that calls it. An `async` helper that enlists for you has no effect on its caller.
- **Await one scheduler call at a time.** They share one connection. Two at once in the same `using` block are refused.
- **Handle database errors yourself.** The store does not retry inside your transaction. After a failed call, roll back.
- **Start the scheduler outside the transaction.** A first `Start()` inside it is refused.

:::caution[Keep the transaction short]
The store holds its locks until you commit or roll back. Until then no other trigger can be picked up, on any server that shares the store.
:::

## With TransactionScope

A `TransactionScope` alone is not enough, because the store opens its own connection outside it. Open a connection inside the scope and enlist that:

<!-- snippet: sample_stores_transactions_scope -->
```csharp
TransactionOptions options = new() { IsolationLevel = IsolationLevel.ReadCommitted };
using TransactionScope scope = new(
    TransactionScopeOption.Required,
    options,
    TransactionScopeAsyncFlowOption.Enabled);

await using DbConnection connection =
    await dataSource.OpenConnectionAsync(cancellationToken);

// your own work on this connection

using (scheduler.EnlistConnection(connection))
{
    await scheduler.ScheduleJob<SendReceipt, Guid>(
        orderId,
        TimeSpan.FromMinutes(5),
        cancellationToken: cancellationToken);
}

scope.Complete();
```
<!-- endSnippet -->

Here the block may end before `Complete()`: the scope tells the scheduler when it has committed.

## SQLite

- Use `EnlistTransaction` with a transaction of the connection. `Microsoft.Data.Sqlite` cannot join a `TransactionScope`, so `EnlistConnection` throws there.
- SQLite has one write lock for the whole database. Your transaction holds it from `BeginTransaction()` until it ends, and every other scheduler operation waits. After 30 seconds (`Default Timeout` in the connection string) that operation fails with "database is locked", and the store [tries it again](../operations/timeouts.md#what-is-retried).
- With `BeginTransaction(deferred: true)`, make the scheduler call before you read anything in the transaction. Otherwise it can block another operation while it waits for it.
- Before 4.11 your own scheduler call could wait for an operation that was waiting for your transaction, until that one failed.

## Other ways

| You want to | Use |
|---|---|
| Enlist without a change at each call | `EnlistmentSource` (4.8 and later), a function that finds the current transaction. See [Use Quartz inside a library](../extend/libraries.md) |
| Have the store always join the ambient transaction and never commit | `store.UseAmbientTransactions()`, for environments that manage transactions for you |

## Next

- [Run a job once](../jobs/run-once.md)
- [Recovery and duplicate runs](../jobs/idempotency.md)
- [Wolverine](../integrations/wolverine.md): messages and jobs in one transaction
