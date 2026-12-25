---
title: Redis locks
description: Let a cluster take its locks in Redis instead of the database.
moved_from: [/packages/redis/]
---

Servers of a cluster take turns with a lock. By default it is a row in the database. `Quartz.Extensions.Redis` moves it to Redis. Jobs and triggers stay in the database.

Most clusters do not need this. Since 4.6, most runs [take no shared lock](../operations/locking.md). Consider it when you see deadlocks or timeouts on `QRTZ_LOCKS`.

```shell
dotnet add package Quartz.Extensions.Redis
```

<!-- snippet: sample_stores_redis_setup -->
```csharp
builder.AddQuartz(q => q.UsePersistentStore(store =>
{
    store.UseSqlServer(connectionString);
    store.UseClustering();
    store.UseRedisLockHandler(redis =>
        redis.RedisConfiguration = "redis-server:6379");
}));
```
<!-- endSnippet -->

:::caution[All servers at once]
Every server of the cluster must use the same kind of lock and the same Redis. One that still locks in the database does not see the others. Stop all of them to switch.
:::

## Options

| Option | Default | Meaning |
|---|---|---|
| `RedisConfiguration` | `localhost:6379` | Connection string of StackExchange.Redis |
| `KeyPrefix` | `quartz:lock:` | Start of each key. The scheduler's name and the lock's name follow |
| `LockTimeToLive` | 30 seconds | When a lock expires by itself, for example after a crash |
| `LockRetryInterval` | 100 milliseconds | Wait between two attempts to take a lock |

## Limits

- **A lock is not extended.** If one database operation takes longer than `LockTimeToLive`, another server can take the lock meanwhile. Raise the value for a slow database.
- **Without Redis nothing is scheduled.** Taking a lock fails with a `LockException`, and the scheduler tries again.
- **One Redis is used, not several.** The handler does not implement Redlock. A lock can be lost when Redis fails over to a replica.

## Next

- [Clustering](../operations/clustering.md)
- [Lock-free firing](../operations/locking.md)
- [Write a lock handler](../extend/lock-handler.md)
