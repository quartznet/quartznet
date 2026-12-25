using System.Data.Common;
using System.Transactions;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Hosting;

namespace Quartz.Documentation.Samples.Stores;

/// <summary>
/// Samples for docs/_content/docs/4.x/stores/transactions.md.
/// </summary>
public static class TransactionsSamples
{
    public static void Accept(IHostApplicationBuilder builder, string connectionString)
    {
        #region sample_stores_transactions_accept

        builder.AddQuartz(q => q.UsePersistentStore(store =>
        {
            store.UsePostgres(connectionString);
            store.ConfigureStore(options => options.AcceptEnlistedTransactions = true);
        }));

        #endregion
    }

    #region sample_stores_transactions_ef_core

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

    #endregion

    public static async Task Scope(
        IScheduler scheduler,
        DbDataSource dataSource,
        Guid orderId,
        CancellationToken cancellationToken)
    {
        #region sample_stores_transactions_scope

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

        #endregion
    }

    public sealed class Order
    {
        public Guid Id { get; set; }
    }

    public sealed class OrdersDbContext(DbContextOptions<OrdersDbContext> options) : DbContext(options)
    {
        public DbSet<Order> Orders => Set<Order>();
    }

    public sealed class SendReceipt : IJob<Guid>
    {
        public ValueTask Execute(
            IJobExecutionContext context,
            Guid orderId,
            CancellationToken cancellationToken = default) => default;
    }
}
