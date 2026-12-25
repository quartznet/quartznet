---
title: Packages
description: Every NuGet package of Quartz.NET 4, what it adds, and where to read about it.
---

Most apps need one package:

```shell
dotnet add package Quartz
```

`Quartz` contains hosting, dependency injection, the in-memory and database stores, clustering, System.Text.Json serialization, health checks, telemetry and the compiler checks. For a database, add its [driver](../stores/drivers.md) too.

Keep all Quartz packages on the same version.

| Package | What it adds | Read |
|---|---|---|
| `Quartz.Dashboard` | A web page to see and control schedulers | [Dashboard](../dashboard/index.md) |
| `Quartz.Dashboard.Agent` | Connects a worker to a dashboard elsewhere (4.5 and later) | [Agent](../dashboard/agent.md) |
| `Quartz.Dashboard.Host` | The dashboard as a .NET tool (4.8 and later) | [Dashboard host](../dashboard/host.md) |
| `Quartz.AspNetCore` | The HTTP API and a health check endpoint | [HTTP API](../http-api/index.md) |
| `Quartz.HttpClient` | An `IScheduler` that calls the HTTP API | [HTTP client](../http-api/client.md) |
| `Quartz.Mcp` | Lets AI agents read and control schedulers (4.9 and later) | [MCP](../mcp.md) |
| `Quartz.Jobs` | Jobs for commands, mail and file watching | [Ready-made jobs](../integrations/quartz-jobs.md) |
| `Quartz.Plugins` | Schedules from files, and logging of every run | [Plugins](../integrations/plugins.md) |
| `Quartz.Plugins.TimeZoneConverter` | More time zone names | [Time zones](../triggers/time-zones.md) |
| `Quartz.EntityFrameworkCore` | The Quartz tables in your EF Core migrations (4.9 and later) | [EF Core](../stores/ef-core.md) |
| `Quartz.Weasel.*` | The Quartz tables in Weasel, one package per database (4.3 and later) | [Weasel](../stores/weasel.md) |
| `Quartz.Extensions.Redis` | Cluster locks in Redis | [Redis locks](../stores/redis-locks.md) |
| `Quartz.Serialization.Newtonsoft` | Json.NET, for data it has already written | [Serialization](../stores/serialization.md) |
| `Quartz.Aspire` | A store set up from an Aspire connection name | [Aspire](../integrations/aspire/index.md) |
| `Quartz.Aspire.Hosting` | The dashboard as an Aspire resource (4.8 and later) | [Aspire](../integrations/aspire/index.md) |

## Packages to remove

These are empty in 4.x. They exist so that automatic updates can reach version 4:

- `Quartz.Extensions.DependencyInjection`, `Quartz.Extensions.Hosting` and `Quartz.Serialization.SystemTextJson` are now part of `Quartz`.
- `Quartz.Serialization.Json` is now `Quartz.Serialization.Newtonsoft`.

## Next

- [Quick start](../quick-start.md)
- [Community packages](../integrations/community.md)
- [Packages and target framework](../upgrade/packages.md), when you come from 3.x
