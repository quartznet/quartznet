# Quartz.NET

Instructions for AI coding agents working in this repository. This file is the single source of truth.
`CLAUDE.md`, `.github/copilot-instructions.md`, `.gemini/settings.json` and `.aider.conf.yml` only point
here: edit this file, never those.

This file states each rule in brief. The full text is in `maintainers/`: read the document your area's
row names before writing code there. Where the two differ, the document wins.

## Where to read first

| You are working on | Read first |
|---|---|
| A public member: adding, renaming or removing one, an overload, an interface member, a name that looks inconsistent | [api-decisions.md](maintainers/api-decisions.md) |
| Cron parsing, `CronFormat`, day-of-week fields | [api-decisions.md](maintainers/api-decisions.md): "Examined in the alpha.5 audit" and "Promises 4.0 makes" |
| `QuartzSchedulerThread`, `JobRunShell`, hosting and DI, `AddQuartz`, `QuartzSchedulerBuilder`, health checks, Aspire, legacy `quartz.*` keys, serializers, telemetry | [architecture.md](maintainers/architecture.md) |
| An `IL2xxx` or `IL3xxx` warning, reflection, feature switches | [architecture.md](maintainers/architecture.md): "Trimming and AOT" |
| Job stores, ADO.NET delegates, the database scripts, migrations | [persistence.md](maintainers/persistence.md) |
| A dashboard page or component: what leads it, its states, its actions, its widths | [dashboard-ui.md](maintainers/dashboard-ui.md) |
| Tests, coverage, benchmarks, how much to check a change | [testing.md](maintainers/testing.md) |
| Documentation pages and samples, package readmes, generated pages, the public API baselines, the migration guide | [documentation.md](maintainers/documentation.md), and `CONTRIBUTING.md`, "Writing style", for prose |
| Porting between `3.x` and `main`, a `4.N.x` patch, release notes, tags | [branches-and-releases.md](maintainers/branches-and-releases.md) |
| This file, the pointer files, `.claude/agents/`, delegating to a subagent | [agent-tooling.md](maintainers/agent-tooling.md) |

## Working on a task

- **Do what was asked.** Name other work worth doing in your report or pull request, and leave it alone.
- **Check a change once, in proportion to its risk.** Run the tests for what you change as you work, and the
  test projects you touched whole, once, at the end. CI runs the rest. A run that passed is repeated only when
  the code under it changed. Go further where a mistake is costly or hides: the fire path, store locking and
  clustering, SQL and migrations, wire and storage formats, the public API (testing.md, "How much to check").
- **Weigh a finding on its evidence**, whether a reviewer, another agent or a bot reports it. Fix what
  holds, answer what does not hold with the reason, and carry on.

## Key Conventions

- **Warnings are errors**, nullable warnings and code style included: a namespace that is not file-scoped
  fails the build. Test projects may turn nullable off.
- **Explicit types over `var`**, everywhere. The build only suggests it.
- **`Quartz` builds with the trim, AOT and single-file analyzers on**, so an `IL2xxx` or `IL3xxx` is an
  error. A new one is new reflection: fix it, never suppress it.
- **Allman brace style** — braces on new lines for methods, types, control blocks, properties, accessors, lambdas.
- **Time comes from `TimeProvider`.** `DateTime.Now`, `DateTimeOffset.Now` and the implicit `DateTime` →
  `DateTimeOffset` cast are banned (`Analyzers/BannedSymbols.txt`).
- **All public APIs return `ValueTask`** rather than `Task` (e.g., `IJob.Execute`, `IScheduler` methods),
  classes too. The one exception is SignalR's `IQuartzDashboardHubClient`.
- **No `Async` suffix** on Quartz-authored members; the bare verb *is* the async one. Only names dictated by a BCL interface (`IHostedService`, `IAsyncDisposable`, `IHealthCheck`) carry it.
- **Every async member ends with `CancellationToken cancellationToken = default`**, without exception.
- **Return concrete collection types, accept abstractions** — `List<T>` or `T[]` out, `IReadOnlyCollection<T>`/`IReadOnlyList<T>` in.
- **No setter-only properties on interfaces.** Identity and configuration arrive by constructor or an explicit context parameter.
- **Target frameworks** — everything targets `net10.0`, except `Quartz`, which also targets `net11.0`
  with runtime async: one source, no `#if` at a call site, the same public API (architecture.md).
  `Quartz.Analyzers` stays `netstandard2.0`: an analyzer runs inside the compiler host, so it links the cron
  parser's sources rather than referencing `Quartz.dll`, and ships inside `Quartz.nupkg` under
  `analyzers/dotnet/cs`.
- **SDK**: .NET 11 SDK (see `global.json`), with `rollForward: latestMinor`. The test hosts and the build
  project are `net10.0` applications, so the .NET 10 runtime has to be installed beside it.
- **License headers** — source files include Apache 2.0 license region at the top.
- **UTF-8 without a byte-order mark** — everything under `src/`, whatever its extension;
  `SourceEncodingTest` fails a file that starts with one; snapshot files (`*.verified.*`, `*.received.*`) are the exemption: they keep the mark Verify wrote, so they still compare line for line with `3.x`'s.
  A script that writes a source file uses Python's `encoding="utf-8"` — never `utf-8-sig` — or
  PowerShell's `-Encoding utf8NoBOM`.

## Rules with a long reason

Each is in brief here and in full in the document named.

- **An inconsistency in the public API is usually deliberate.** Names, overload sets and designs that
  were examined and kept are listed with their reasons; do not "finish" one (api-decisions.md).
- **A 4.x patch is additive**, its baseline diff additions only, and a member added to a public interface
  lands as a default interface member (api-decisions.md, "Promises 4.0 makes").
- **Never hand-edit a public API baseline** (`PublicApiTest_*.verified.txt`). Review the diff, accept it,
  and add its rows to `docs/_content/docs/4.x/upgrade/4.N.md`, the page of the release in work (documentation.md).
- **The documentation site has a folder per version**, `docs/_content/docs/<version>/`. A page speaks about its own
  version only: `4.x/` is updated, `3.x/` keeps the old names, and a moved page leaves a redirect (documentation.md).
- **A documentation page leads with the preferred way and leaves out what changes nothing for the reader.** Defaults,
  limits, warnings, security notes and breaking changes always stay (`CONTRIBUTING.md`, "Writing style").
- **C# in a documentation page is generated** from `src/Quartz.Documentation.Samples` by
  `dotnet fallout DocsSnippets`, never typed (documentation.md).
- **Database migrations are generated** from `build/Build.DatabaseMigrations.Scripts.cs` by
  `dotnet fallout GenerateMigrations`, never hand-edited, and ship for every dialect (persistence.md).
- **A workflow with an `<auto-generated>` header is generated** from `build/Build.CI.GitHubActions.cs`:
  change the attribute and regenerate. `docs.yml`, `docs-pr.yml`, `sonar.yml` and `publish-container.yml`
  are hand-written.
- **After `TriggersFired`, clean up with `TriggeredJobComplete`**, never `ReleaseAcquiredTrigger`
  (architecture.md).
- **A new setting is a typed option plus a `QuartzPropertyBridge` entry**, never a `quartz.*` string read
  somewhere else (architecture.md).
- **Release notes are the GitHub release.** There is no changelog file (branches-and-releases.md).
- **The documentation advertises no commercial product**: no listing, link or price for one, a vendor's
  integration of its own product included. Microsoft's platform, the shipped databases and facts about a
  compared alternative are the exceptions (documentation.md).

## Build & Test

Build the solution (uses the [Fallout](https://fallout.build/) build system):

```shell
# Windows
build.cmd

# Linux/macOS
./build.sh
```

Run unit tests, or one by name. `global.json` selects Microsoft.Testing.Platform, which has no `--logger`, `--collect` or `--blame-*`:

```shell
dotnet test --project src/Quartz.Tests.Unit/Quartz.Tests.Unit.csproj
dotnet test --project src/Quartz.Tests.Unit/Quartz.Tests.Unit.csproj --filter "FullyQualifiedName~CronExpressionTest.TestIsSatisfiedBy"
```

Integration tests need a running Docker daemon (Testcontainers provisions the databases):

```shell
.\build.cmd Compile UnitTest IntegrationTest
```

The unit workflow runs `dotnet fallout VerifyMigrations VerifySchema Compile UnitTest BenchmarkSmoke WolverineSmoke ExamplesSmoke ContainerSmoke PublishTrimmed PublishAot`; run the whole list before a pull request that touches a project file, a migration or a benchmark, with `PublishAot` from a shell whose `PATH` has the Visual Studio installer folder (ILCompiler shells out to `vswhere`).

The test framework is **NUnit** with **AwesomeAssertions** and **FakeItEasy** for mocking. Snapshot tests call `Snapshot.Verify`, a small helper on DiffPlex (testing.md, "Snapshots"); Verify itself stays out: from version 33 its licence is one the repository does not take. A bunit read after `.Click()` or `.Change()` is a `WaitForAssertion`. SQL is a `static readonly` constant built from `StdAdoConstants.TablePrefixSubst` and substituted at the command site — Sonar fails the gate (S2077) on interpolation there.

**Use AwesomeAssertions (`.Should()`) rather than NUnit's `Assert`** in anything new; testing.md shows the
forms. Sonar's coverage gate counts the unit projects only (testing.md).

## What differs from Quartz 3.x and Java Quartz

- **`IJob.Execute` takes the cancellation token as a parameter.** It is the same one as
  `IJobExecutionContext.CancellationToken`, given again so that `CA2016` flags a job that does not forward it.
- **DI and hosting are in the core `Quartz` package** (`src/Quartz/Configuration/`, `src/Quartz/Hosting/`), and
  the container constructs the scheduler: there is no properties-based `StdSchedulerFactory` and no reflective
  instantiation from a type name.
- **`UsePersistentStore` sets up the ADO.NET store.** Without it a scheduler runs on `RAMJobStore`
  (persistence.md).
