# Testing

How much to check a change, how tests are written, what the coverage gate counts, and which runs a green unit
suite does not cover. The commands are in `AGENTS.md`.

`AGENTS.md` states each rule here in brief and routes to this document, which holds the full text
and wins where the two differ.

## How much to check

Each check runs once, on the finished change. CI runs the unit suites on Windows, Linux and macOS and the
integration suites on every database, so a local run is for what the change can break.

| The change | Check it with |
|---|---|
| Documentation pages | `dotnet fallout Docs`, which fills in the samples and fails on a broken link, anchor, API name or sample |
| A package readme | `dotnet fallout VerifyDocsSnippets` and `PackageReadmeTest` |
| `AGENTS.md`, a file that points to it, `maintainers/`, `.claude/agents/` | `AgentInstructionsTest` |
| Code | `dotnet build Quartz.slnx`, the tests for the change, then each unit project it touches, whole |
| A public member | The same. The unit projects hold the API baselines |
| A store or SQL | Also the integration tests for it, on every dialect the SQL runs on, after `docker info`. Without Docker, say so in the report |
| The fire path, locking, clustering, recovery | Also both stores, and as many runs as it takes to trust a test that depends on timing |
| A wire or storage format | Also a test that reads what the previous release wrote: nodes of two versions share a store during an upgrade |
| A project file, a migration, a benchmark | The unit workflow's target list, in `AGENTS.md` |
| A dashboard page or component | Also the browser check ([agent-tooling.md](agent-tooling.md)) |

A bug fix starts from a test that fails on the unfixed code. Benchmark a change only when it is about speed or
allocations, or adds work to every firing.

## Assertions

**Use AwesomeAssertions (`.Should()`) rather than NUnit's `Assert`.** `AwesomeAssertions` is a
global using in the test projects, so no `using` is needed. It produces far better failure messages,
which is most of the value of a test that has just failed.

```csharp
// Preferred
scheduler.SchedulerName.Should().Be("core");
options.Context.Should().ContainKey("environment").WhoseValue.Should().Be("staging");
threadPool.Should().BeOfType<DefaultThreadPool>();
limits.Should().NotBeNull();
schedulers.Should().NotContain(x => x.IsShutdown);

// Reason strings explain *why*, and show up in the failure message
reporting.Should().NotBeSameAs(defaultStore,
    "each scheduler must own its job store, otherwise they share trigger state");

// Exceptions
var act = async () => await factory.GetScheduler();
await act.Should().ThrowAsync<SchedulerConfigException>()
    .WithMessage("*IdleWaitTime*");

// Avoid
Assert.That(scheduler.SchedulerName, Is.EqualTo("core"));
Assert.Multiple(() => { ... });
Assert.ThrowsAsync<SchedulerConfigException>(async () => await factory.GetScheduler());
```

`Assert.Multiple` is unnecessary — AwesomeAssertions reports each failed assertion, and
`AssertionScope` is available when several assertions really must be evaluated as a group.

NUnit's `Assert` still appears in older tests; leave it alone unless you are already editing that
code, and use AwesomeAssertions for anything new.

## Snapshots

A test that pins a whole rendering — a public API baseline, a log event catalogue, a generated file, an
HTTP body — compares it with a file under its project's `Verify/` folder:

```csharp
await Snapshot.Verify(rendered, "MeterCatalogueTest_Instruments");          // Verify/MeterCatalogueTest_Instruments.verified.txt
await Snapshot.Verify(script, $"QuartzModelTest_CreateScript_{dialect}", "sql");
await Snapshot.VerifyJson(body, "WireFormatSnapshotTest_CronTriggerBody");    // indented two spaces
```

`Snapshot` (`src/Quartz.Tests.Unit/Snapshot.cs`, linked into each test project with snapshots) compares
exactly but for line endings, and on a difference fails with the changed lines and writes the text it
got to the `*.received.*` file beside the snapshot. Read the diff; if the change is intended, accept it
by moving the received file over the verified one, or all of them at once:

```shell
# PowerShell
Get-ChildItem src -Recurse -Filter *.received.* | ForEach-Object { Move-Item $_.FullName ($_.FullName -replace '\.received\.', '.verified.') -Force }
# bash
find src -name '*.received.*' -not -path '*/bin/*' -not -path '*/obj/*' | while read -r f; do mv "$f" "${f/.received./.verified.}"; done
```

A new snapshot starts the same way: the first run fails and leaves the received file to read and rename.
Snapshots are written as UTF-8 with a byte-order mark, which `SourceEncodingTest` exempts, because
`3.x` writes its copies of the baselines with the Verify library and a mark on one side only would show
in every `git diff` between the branches. Verify itself is not used here: from version 33 its licence is
one the repository does not take, and the helper is what replaced it.

## Coverage

SonarCloud's new-code condition — 80 % of new lines — reads only what `dotnet fallout Compile UnitTest
--coverage` collects: `Quartz.Tests.Unit`, `Quartz.Tests.AspNetCore`, `Quartz.Analyzers.Tests`,
`Quartz.Tests.Interceptors` and `Quartz.Tests.Aspire` (`build/Build.cs`, `UnitTest`). The dashboard host is
tested over `WebApplicationFactory` in `Quartz.Tests.AspNetCore`; `Quartz.Aspire.Hosting` only in
`Quartz.Tests.Aspire`, the one project that references `Aspire.Hosting`. `Quartz.Tests.Integration` never feeds it, so
product code only an integration test reaches counts as uncovered.

| Code | Unit-level test |
|---|---|
| An ADO.NET store path | A file SQLite database: `UseSqlite(...)` plus `ProvisionSchema()` creates the tables |
| An `IJobStore` default interface member | A fake that does not override it: `A.CallTo(...).CallsBaseMethod()` |
| A new `IScheduler` member | The forwarding through `DeferredScheduler` and `DelegatingScheduler` |

Per-file figures for a pull request: `https://sonarcloud.io/api/measures/component?component=quartznet_quartznet:<path>&pullRequest=<n>&metricKeys=new_lines_to_cover,new_uncovered_lines`
(read `measures[].periods[0].value`).

## Runs the unit suite does not cover

- **`dotnet fallout BenchmarkSmoke`** runs every benchmark once, on `net10.0`. Run it when a change touches a
  type `src/Quartz.Benchmark` uses: triggers, `TriggerHeader`, scheduler internals, serialization shapes. By hand
  it is `dotnet run -c Release -f net10.0 --project src/Quartz.Benchmark -- --smoke`. The project also targets
  `net11.0`, for Quartz's runtime-async asset, so `dotnet run` needs `-f`, and `-f net11.0` smokes that build.
- **`dotnet fallout PublishTrimmed PublishAot`** is where an `IL2xxx` or `IL3xxx` shows up; see
  [architecture.md](architecture.md), "Trimming and AOT".
- **`dotnet fallout ContainerSmoke`** builds the dashboard host's image into a local Linux Docker engine, runs
  it and removes it. It then publishes both architectures to a throwaway `registry:2` with the command a
  release runs, and checks that the index lists `linux/amd64` and `linux/arm64`. Run it when a change touches
  `src/Quartz.Dashboard.Host`, its csproj, or a project it references; it skips, with a warning, where no Linux
  engine answers.
- **`dotnet fallout WolverineSmoke ExamplesSmoke`** start the Wolverine sample and the examples out of
  process, and fail when an effect they assert does not arrive.
- **`pr-tests-unit-net11`** is the .NET 11 leg (#4211), on ubuntu and only for changes to `src/`, `build/`,
  `database/` and the root build files. `dotnet fallout Compile UnitTest --unit-test-runtime 11` builds
  `Quartz.Tests.Unit` for `net11.0`, so it loads `Quartz`'s runtime-async asset (#4341;
  [architecture.md](architecture.md), "Target frameworks"). It rolls the other test hosts forward to the newest
  runtime installed, and fails unless each host reports .NET 11. The leg sets `UnitTestRuntime` in its
  environment, where MSBuild reads it, and `build/Build.cs` puts a command-line value there too. Compile with
  the same setting: `UnitTest` fails before any test runs when the `Quartz.Tests.Unit` it finds was built for
  another framework, as its `runtimeconfig.json` says. `dotnet fallout Pack
  Net11ConsumerSmoke` builds `build/net11-consumer` with the .NET 11 SDK outside the repository, from the
  packed packages: a Debug web application with the dashboard at a custom path, then both trim canaries
  trimmed and native. Both need the .NET 11 SDK installed; the native publish on Windows needs `vswhere`
  on `PATH`, as `PublishAot` does.
- **`pr-tests-weasel10`** runs the Quartz.Weasel packages, compiled against the floor of their Weasel range, on
  Weasel 10 (#4451), on ubuntu for the same paths. `dotnet fallout Compile WeaselTest --weasel-test-version
  10.0.0` gives `Quartz.Tests.Unit` and `Quartz.Tests.Integration` the graph `src/QuartzWeaselTestGraph.targets`
  describes: Weasel 10, its drivers, Marten 10 and Wolverine 7. It runs their Weasel tests against every
  database, or the one `--database` names. `WeaselTestGraphTest` fails unless every Weasel assembly loaded is
  the version asked for. Compile and test with the same setting, as for `UnitTestRuntime`. A Weasel test needs
  no change to run on both graphs; one that checks Marten or Wolverine versions reads `WeaselTestGraph`.
