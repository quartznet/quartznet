---
title: Packages and target framework
description: Which package references to remove, which to replace, and which target framework 4.x needs.
---

For most applications the change is to delete three references and keep `Quartz`:

```diff
- <PackageReference Include="Quartz.Extensions.DependencyInjection" Version="3.*" />
- <PackageReference Include="Quartz.Extensions.Hosting" Version="3.*" />
- <PackageReference Include="Quartz.Serialization.SystemTextJson" Version="3.*" />
+ <PackageReference Include="Quartz" Version="4.*" />
```

If one of them stays on 3.x, its types exist twice. The build then fails with `CS0433`, "The type 'QuartzOptions' exists in both…", or with `CS0121` on `AddQuartz`.

## Target framework

4.x needs **.NET 10 or later**. `Quartz` also has a `net11.0` build (4.8 and later), which NuGet picks by itself. There is no `netstandard2.0` build.

A library that still serves older targets keeps 3.x for those. See [Use Quartz.NET in a library](../extend/libraries.md).

## What happened to each package

| 3.x package | In 4.x |
|---|---|
| `Quartz.Extensions.DependencyInjection` | Remove. Part of `Quartz` |
| `Quartz.Extensions.Hosting` | Remove. Part of `Quartz` |
| `Quartz.Serialization.SystemTextJson` | Remove. Part of `Quartz` |
| `Quartz.Serialization.Json` | `Quartz.Serialization.Newtonsoft` |
| `Quartz.AspNetCore` | Keep it for the [HTTP API](../http-api/index.md) or the [dashboard](../dashboard/index.md). The health check is in `Quartz` |
| `Quartz.OpenTracing` | Remove, with `AddQuartzOpenTracing`. No successor |
| `OpenTelemetry.Instrumentation.Quartz` | Remove. See below |

The first four exist as empty 4.x packages, so that update bots can move them. Delete them all the same.

:::caution[Traces stop without an error]
`OpenTelemetry.Instrumentation.Quartz` listens to events that 4.x does not send, so you get no spans. Remove it and add `AddSource(QuartzInstrumentation.ActivitySourceName)`. See [Telemetry](telemetry.md).
:::

A setting that names a type in a merged package, such as `…, Quartz.Extensions.Hosting`, still works. Quartz looks in `Quartz` and logs a warning.

## MassTransit.Quartz {#masstransit-quartz}

`MassTransit.Quartz` is built for the 3.x API and has no upper limit on its `Quartz` version. With 4.x it fails to build with `CS0121`, or fails at startup with a `FileNotFoundException`. Versions 8.5.10 and 9.2.2, checked in September 2026, both do.

Stay on 3.x, and make NuGet refuse 4.x:

```xml
<PackageReference Include="Quartz" Version="[3.22.0, 4.0)" />
```

## Next

- [Upgrade a 3.x database](database.md)
- [Configuration and hosting](configuration.md)
- [All packages](../reference/packages.md)
