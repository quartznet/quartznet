---
title: Quartz.NET 4.x
description: Guides and reference for Quartz.NET 4, the job scheduler for .NET 10 and later.
moved_from: [/how-tos/]
---

Quartz.NET runs jobs inside your .NET app: on a schedule, at a moment, or when another job is done. Start with the [quick start](quick-start.md). It takes five minutes.

| You want to | Start here |
|---|---|
| Know the words Quartz uses | [Jobs, triggers and the scheduler](concepts.md) |
| Write, retry, limit or test a job | [Jobs](jobs/index.md) |
| Choose when it runs | [Triggers](triggers/index.md) |
| Set up a scheduler | [Configuration](configuration/index.md) |
| Keep schedules in a database | [Job stores](stores/index.md) |
| Serve several customers from one app | [Tenants](tenancy/index.md) |
| Run it in production, on several servers | [Operations](operations/index.md) |
| See and control it in a browser | [Dashboard](dashboard/index.md) |
| Control it from another program or an AI agent | [HTTP API](http-api/index.md), [MCP](mcp.md) |
| Use it with Aspire or Wolverine | [Aspire](integrations/aspire/index.md), [Wolverine](integrations/wolverine.md) |
| Look something up | [Options](reference/configuration/index.md), [cron](reference/cron.md), [diagnostics](reference/diagnostics.md), [log events](reference/log-events.md), [API](api:Quartz) |

**Coming from somewhere else?** [Compare Quartz.NET with other schedulers](comparison.md), or go straight to [Hangfire](from-hangfire.md), [TickerQ](from-tickerq.md) or [Quartz.NET 3.x](upgrade/index.md).

Version 4 needs .NET 10 or later. [Version 3](/docs/3.x/) is maintained too, and runs on .NET Framework 4.6.2 and later, .NET 8 and later, and .NET Standard 2.0. For questions, use [GitHub Discussions](https://github.com/quartznet/quartznet/discussions).
