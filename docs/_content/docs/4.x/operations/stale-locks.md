---
title: A lock held by a dead connection
description: Free a cluster that stopped firing because the database still holds the lock of a node that is gone.
---

A node can lose its network while it holds the cluster's lock. The database does not notice, keeps the session and its lock, and every other node waits. Set two things before it happens: a timeout in Quartz, and a setting on the database server that drops the dead session.

## Recognize it

- All nodes stop firing at the same moment, and `Status` is still `Running`.
- After 30 seconds, each waiting node logs warning `3716`. It is often the only sign, so alert on it.
- In the database, a session waits for `QRTZ_LOCKS`. The session that blocks it belongs to a client that no longer exists.

Find the blocking session:

::::tabs[Database]

:::tab[SQL Server]

```sql
SELECT session_id, blocking_session_id, wait_type, wait_time
FROM sys.dm_exec_requests
WHERE blocking_session_id <> 0;
```

:::

:::tab[PostgreSQL]

```sql
SELECT pid, state, state_change, client_addr, pg_blocking_pids(pid) AS blocked_by
FROM pg_stat_activity
WHERE backend_type = 'client backend';
```

The blocking session is `idle in transaction`.

:::

:::tab[MySQL]

```sql
SELECT * FROM performance_schema.data_lock_waits;
```

:::

:::tab[Oracle]

```sql
SELECT sid, serial#, status, last_call_et, blocking_session, event
FROM v$session
WHERE blocking_session IS NOT NULL
   OR sid IN (SELECT blocking_session FROM v$session);
```

:::

::::

## Free the lock now {#a-lock-held-by-a-connection-that-is-gone}

End the blocking session in the database, for example with `KILL` in SQL Server or `pg_terminate_backend` in PostgreSQL. Check first that its client is really gone. The nodes continue by themselves. Quartz cannot do this for you: only the server can end another session.

## Let the server drop dead sessions

This frees the lock without you. Set it on the **server**:

| Database | Setting | Default |
|---|---|---|
| SQL Server | [Keep Alive](https://learn.microsoft.com/en-us/sql/tools/configuration-manager/tcp-ip-properties-protocols-tab) of the TCP/IP protocol | 30 seconds, so usually nothing to do |
| PostgreSQL | [`tcp_keepalives_idle`, `_interval`, `_count`](https://www.postgresql.org/docs/current/runtime-config-connection.html#GUC-TCP-KEEPALIVES-IDLE) | From the operating system, often two hours |
| PostgreSQL | [`idle_in_transaction_session_timeout`](https://www.postgresql.org/docs/current/runtime-config-client.html#GUC-IDLE-IN-TRANSACTION-SESSION-TIMEOUT) | Off |
| MySQL | `net.ipv4.tcp_keepalive_time` of the operating system | Two hours on Linux |
| Oracle | [`SQLNET.EXPIRE_TIME`](https://docs.oracle.com/en/database/oracle/oracle-database/21/netrf/parameters-for-the-sqlnet.ora.html) in the server's `sqlnet.ora`, in minutes | `0`, off |
| Oracle 19c and later | [`MAX_IDLE_BLOCKER_TIME`](https://docs.oracle.com/en/database/oracle/oracle-database/23/refrn/MAX_IDLE_BLOCKER_TIME.html), in minutes | Off |

A few minutes is a good value. Keepalive settings of the *client*, such as `Keep Alive=true` in a connection string, do not help here.

## Limit the wait

A timeout does not free the lock. It turns a silent wait into an error that Quartz logs and retries. Set `CommandTimeout`, as [Database timeouts and retries](timeouts.md) shows. A lock timeout of the database works as well:

| Database | Setting |
|---|---|
| PostgreSQL | `Options=-c lock_timeout=20000` in the connection string |
| MySQL | `innodb_lock_wait_timeout`, 50 seconds by default |
| Oracle | `FOR UPDATE WAIT` in the lock statement, as below. It fails with `ORA-30006` |

<!-- snippet: sample_operations_stale_locks_oracle -->
```csharp
store.UseOracle(connectionString);
store.ConfigureStore(options =>
{
    options.CommandTimeout = TimeSpan.FromSeconds(30);

    // {0} is the table prefix. The driver's parameter prefix replaces the @.
    options.SelectWithLockSql =
        "SELECT * FROM {0}LOCKS WHERE SCHED_NAME = @schedulerName "
        + "AND LOCK_NAME = @lockName FOR UPDATE WAIT 20";
});
```
<!-- endSnippet -->

Quartz tries the lock three times, reports the failure to `SchedulerError` on your listeners, and tries again later. It continues as soon as the lock is free.

## Test it

1. Suspend a node in a debugger while it holds the lock.
2. Disable the network of that machine. Do not kill the process: that closes the connection properly, and the lock is freed.
3. Check that the other nodes log warning `3716`, and that they fire again once the server drops the session.

## Next

- [Database timeouts and retries](timeouts.md)
- [Lock-free firing](locking.md)
- [Nothing is firing](diagnose.md)
