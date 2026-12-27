---
title: Community packages
description: Open-source packages by other authors that work with Quartz.NET, and which of them support version 4.
moved_from: [/packages/quartz-3rd-party-plugins/]
wrap_names: true
---

The Quartz.NET project does not maintain these packages. Check the one you want: most are built for Quartz.NET 3 and do not load in a 4.x app.

The table shows the newest releases as of December 2026.

| Package | What it does | Works with 4.x |
|---|---|---|
| [AppAny.Quartz.EntityFrameworkCore.Migrations](https://github.com/appany/AppAny.Quartz.EntityFrameworkCore.Migrations) | Creates the Quartz tables with EF Core migrations | Yes. From 4.9, prefer [Quartz.EntityFrameworkCore](../stores/ef-core.md) |
| [Autofac.Extras.Quartz](https://github.com/alphacloud/Autofac.Extras.Quartz) | Creates jobs from an Autofac container | No, the package requires a version below 4.0 |
| [CrystalQuartz](https://github.com/guryanovev/CrystalQuartz) | A web page for the schedulers of an app | No. Use [Quartz.Dashboard](../dashboard/index.md) |
| [NaturalCron.Quartz](https://github.com/hugoj0s3/NaturalCron) | Schedules written as sentences | No, an alpha release for 3.x |
| [Quartz.NET-CosmosDB](https://github.com/Oriflame/cosmosdb-quartznet) | Job store in Azure Cosmos DB | No |
| [Quartz.NET-MongoDB](https://github.com/glucaci/mongodb-quartz-net) | Job store in MongoDB | No, the 4.0.0 previews of the package need Quartz.NET 3 |
| [Quartz Supervisor](https://github.com/nathan5580/QuartzSupervisor) | Monitor Quartz.NET 3 and 4 services together; separate ASP.NET Core connector for Quartz 3.18.1+ | Yes. Dashboard on .NET 10/11, currently 1.0.0-rc.1. |
| [SilkierQuartz](https://github.com/maikebing/SilkierQuartz) | A web page to manage schedulers | No. Use [Quartz.Dashboard](../dashboard/index.md) |
| [Weasel.Quartz](https://github.com/Hawxy/Weasel.Quartz) | Creates the Quartz tables with Weasel | No, archived. Use [Quartz.Weasel](../stores/weasel.md) |

:::caution[A 3.x package can fail late]
NuGet may let you install a package built for 3.x, and your app may compile. The package then fails when it first calls a type or a member that 4.0 moved or removed.
:::

With Autofac as the container of your host you need no extra package: Quartz creates jobs from the host's service provider.

## Is your package missing?

If you maintain a package that works with 4.x, [open a pull request](https://github.com/quartznet/quartznet/pulls) for this page. The listing is for open-source packages.

Moving a package from 3.x to 4.x? [What happened to a name](../upgrade/names.md) lists the replacements, and [Write a job store](../extend/job-store.md) shows the current store interface.

## Next

- [All official packages](../reference/packages.md)
- [Extend Quartz.NET](../extend/index.md)
