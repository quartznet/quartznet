# How to contribute

The easiest way to contribute is to open an issue and start a discussion. 
Then we can decide if and how a feature or a change could be implemented and if you should submit a pull requests with code changes.

Also read this first: [Being a good open source citizen](https://hackernoon.com/being-a-good-open-source-citizen-9060d0ab9732#.x3hocgw85)

By taking part you agree to the [Code of Conduct](CODE_OF_CONDUCT.md), which is the Contributor
Covenant 2.1. Security reports go through [SECURITY.md](.github/SECURITY.md) rather than a public
issue.

## General feedback and discussions

Please start a discussion on the [core repo issue tracker](https://github.com/quartznet/quartznet/issues).

## Building

Run `build.cmd` or `build.sh` from the command line. The scripts restore the [Fallout](https://fallout.build/) CLI from
`.config/dotnet-tools.json` and hand the arguments to it, so no global tool install is needed.

## Testing

Run a test project, or part of one, with `dotnet test --project`. The tests are NUnit on
Microsoft.Testing.Platform (MTP), and `global.json` puts `dotnet test` in its MTP mode:

```shell
dotnet test --project src/Quartz.Tests.Unit/Quartz.Tests.Unit.csproj
dotnet test --project src/Quartz.Tests.Unit/Quartz.Tests.Unit.csproj --filter "FullyQualifiedName~CronExpressionTest"
```

`--filter` takes the same expressions as before. VSTest's options do not exist in MTP mode:

| VSTest | MTP |
| --- | --- |
| `--logger trx` | `--report-trx` |
| `--logger "console;verbosity=detailed"` | `--output Detailed` |
| `--collect "XPlat Code Coverage"` | `--coverlet`, configured in `testconfig.json` |
| `--blame-hang --blame-hang-timeout 3m` | `--hangdump --hangdump-timeout 3m` |
| `--blame-crash` | `--crashdump` |

### Running tests in Rider, Visual Studio and VS Code

* **Rider** needs `Microsoft.NET.Test.Sdk` to discover NUnit tests on MTP
  ([RIDER-131530](https://youtrack.jetbrains.com/issue/RIDER-131530)), so every test project keeps it and
  Rider runs them through VSTest. Its "Enable Testing Platform support" setting is optional.
* **Rider 2026.1 and 2026.2** delete `global.json`'s `test` section when "Manage .NET SDK" saves the file
  ([RIDER-140778](https://youtrack.jetbrains.com/issue/RIDER-140778), fixed in 2026.3). Put it back;
  `TestRunnerConfigurationTest` fails until you do.
* **Visual Studio and VS Code** need no setup of their own. Each test project runs under MTP and under
  VSTest.

### Integration tests

Integration tests provision their database dependencies through Testcontainers for .NET.

* Ensure your Docker daemon is running
* Name the database to run against: `.\build.cmd Compile UnitTest IntegrationTest --database postgres`.
  The values are `postgres`, `sqlserver`, `mysql`, `oracle`, `firebird`, `sqlite`, `redis`, `basic`
  (everything that needs no database) and `all`, and they set both the test-category filter and the
  `QUARTZ_TEST_DATABASE` variable the Testcontainers fixture reads. Naming none means `all`, which
  starts seven containers before a single test runs — one each for PostgreSQL, MySQL, Oracle, Firebird
  and Redis, and two for SQL Server; the Oracle one is what makes that wait long. `redis` starts two:
  its own, and a PostgreSQL for the two schedulers of `RedisTwoNodeTest` to share, because Redis there
  is the lock rather than the store.
* `--database firebird --firebird-image firebirdsql/firebird:3` (or `:4`, `:5`) runs the tests that touch
  Firebird's catalog — provisioning, migrations and Quartz.Weasel.Firebird — on that version. CI runs all
  three.

This builds and runs tests the way the CI server does. `IntegrationTest` is skipped on one machine
only: a Windows or macOS CI leg, neither of which has a Docker daemon. It runs on yours.

The half-hour clustered soak is excluded from every one of those runs, `all` included, because a leg
that ran it would read as a hung job rather than as thoroughness. It is a release gate, run by hand
through `dotnet test` rather than through the build; `ClusteredSoakTestBase` gives the command.

## Documentation

The site, <https://www.quartz-scheduler.net>, is built from this **`main`** branch. The `3.x` branch has no `docs/` folder.

| Folder | What it holds |
|---|---|
| `docs/_content/docs/4.x/` | The current version. New features and renames are documented here. |
| `docs/_content/docs/3.x/` | The maintained version. It keeps the names of 3.x. |
| `docs/_content/docs/2.x/`, `1.x/` | Old versions, left as they are. |
| `docs/_content/posts/` | Blog posts. |
| `docs/_data/` | The sidebar of each version, the redirects, the list of versions, the theme. |
| `docs/douze.yml` | How the pages become a site. |

Every packable project also has a `src/<Project>/README.md`, on both branches. When a change touches a 3.x page and its package's readme, change the readme in a companion pull request to `3.x`.

### Writing style

Readers arrive from a search with one question and scan for the answer. A page is reference material, and most pages are shorter than 1,500 words.

**The shape of a page**

1. **What you get**, in one or two sentences. No "this page describes".
2. **The preferred way**, with a sample that works when copied.
3. **Options**, as a table with their defaults.
4. **Limits and warnings.**
5. **Other ways**, each with when to choose it.
6. **Links** to the next pages a reader needs.

A page leaves out the parts it has no use for.

**The preferred way comes first.** Where there are several ways to do something and one is better, lead with it and say so:

| Task | Preferred way |
|---|---|
| Host a scheduler | `builder.AddQuartz(…)` and `AddQuartzHostedService(options => options.WaitForJobsToComplete = true)` |
| Run a job once | `scheduler.ScheduleJob<TJob, TInput>(input, delay)` with an `IJob<TInput>` |
| Keep jobs in a database | `UsePersistentStore` with `StoreJobDataAsStrings = true`, `UseClustering()` and `UseExecutionHistory()` |
| Set an option | The typed option, not its `quartz.*` key |

Attributes, fluent code and lambdas are three equal ways to declare a recurring job. A page that needs one uses the way that fits its topic, or shows all three in tabs named `Declare a job`.

**The text**

* **Answer first.** A section's first sentence says what to do or what happens. Add a reason only if it changes what the reader does, and keep it to a sentence.
* **Short sentences.** One idea each, rarely over 25 words. No chains of dashes and asides.
* **Structure over paragraphs.** A table for options, defaults and comparisons, a numbered list for steps, bullets for conditions. A table cell is a phrase, a value or a link.
* **Show, then stop.** Do not narrate a sample line by line.
* **Say it once.** Link to the page that owns a topic instead of explaining it again.
* **Plain words.** Prefer "use", "set", "runs", "fails" to metaphor.
* **No quotations and no "Sources" sections.** If another product's behaviour matters, say it in one line and link to it.
* **One version per page.** A 4.x page does not explain 3.x. What changed since 3.x belongs under `upgrade/`.

**What stays and what goes**

* **Always keep** defaults, limits, warnings, security notes, breaking changes, and the version a feature arrived in.
* **Leave out** what changes nothing for the reader: why the code is built that way, how it behaved in an earlier 4.x release, what a screen looks like, measurements, rare cases with no action to take.

An example. Before:

> ADO.NET counts whole seconds, and Quartz rounds **up** — `00:00:01.500` is applied as 2 seconds — because rounding a sub-second value down gives `0`, which every provider reads as "wait forever".

After:

> Rounded up to whole seconds: `00:00:01.500` becomes 2 seconds.

### Markdown on the site

Front matter needs a `title` and a `description`. The page shows both: the title as its heading and the description, one sentence, below it. The text starts with a paragraph that does not repeat them.

| For | Write |
|---|---|
| A note, a tip, a warning, a danger | `:::note`, `:::tip`, `:::caution`, `:::danger`, with an optional `[Title]`, and `:::` after it |
| The same thing in several forms | `::::tabs[Name]` around `:::tab[Label]` … `:::`, then `::::`. Tabs with the same name remember the reader's choice on every page |
| A file name on a sample | ` ```json title="appsettings.json" `. A first line `// Program.cs` in a sample does the same for C# |
| Lines to look at | ` ```json {2,5-7} ` |
| A change to make | ` ```diff lang=csharp ` with `-` and `+` lines |
| A long sample | ` ```json collapse={10-40} ` |
| A type of the API | `[](api:Quartz.IScheduler.PauseJob)`. A misspelt name fails the build |
| An order, a flow or connections that a list or a table cannot show | A `mermaid` fence with an `accTitle`, its name for screen readers |
| A stable anchor for a heading | `## Heading {#anchor}` |
| A sample that is only part of a file | `nocheck` after `json`, `yaml` or `xml` |

Link to another page with its file, `[Retries](../jobs/retries.md#backoff)`. When a page moves, add its old address to `docs/_data/redirects.yml`.

The tab group names in use: `Declare a job` (`Attributes`, `Fluent`, `Lambda`), `Configure in` (`C#`, `appsettings.json`), `Database` (`SQL Server`, `PostgreSQL`, `MySQL`, `Oracle`, `SQLite`, `Firebird`).

### Building the site

```shell
dotnet tool restore
dotnet fallout Docs              # builds the site and both API references into docs/_site
dotnet douze serve -s docs       # shows it at http://localhost:8080 and rebuilds what you change
```

Add `--var hovers=off` to `serve` to leave out the types on hover, which take a few seconds to compute.

`dotnet fallout Docs` fails on a broken link, anchor or API name, on a JSON, YAML or XML sample that does not parse, and on any warning. Run it once before `serve`: it collects the assemblies of the API references.

### Code samples in the documentation

**Do not type C# into a markdown file.** Write it as ordinary code in [`src/Quartz.Documentation.Samples`](src/Quartz.Documentation.Samples), a project in the solution. A sample that stops compiling fails the build, and the page is generated from it.

Wrap the lines the page should show in a `#region`, named `sample_` followed by something unique:

```csharp
public static void ShutdownUnderAHost(IServiceCollection services)
{
    #region sample_plugins_shutdown_under_a_host

    services.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

    #endregion
}
```

Then put a marker pair where the fenced block would have gone:

```markdown
<!-- snippet: sample_plugins_shutdown_under_a_host -->
<!-- endSnippet -->
```

and run `dotnet fallout DocsSnippets` to fill it in. Commit the filled-in markdown. The same markers work in the package readmes.

* **Names are unique across the samples project.** `DocsSnippets` fails on a duplicate.
* **The region's indentation is removed.** Put the region inside an `AddQuartz(q => { … })` body, and the page shows just the `q.…` lines.
* **Two samples can show a type of the same name** in different namespaces or nested classes. The region never includes the enclosing declaration.
* **A page that must show `using` directives** needs its region to start at the top of a file, which then has no namespace of its own. See `CustomCalendarSample.cs`.
* **Keep lines under 90 characters.** A longer one is cut off on the page. Put the parameters of `Execute` on lines of their own.
* **Warnings are errors here too.** Only the style analyzers are turned down.
* **Some blocks stay plain fences**: a package this repository does not reference, AppHost code (`src/Quartz.Examples.Aspire.AppHost` compiles the same calls), the `BinaryFormatter` migration sample. Do not add a dependency only to compile a sample. An HTML comment above the fence, beginning `Not a compiled sample`, says why.
* **A plain fence that a compiled example backs says where it came from**, in an HTML comment `Copied from <path>:<line>` above it. The Wolverine page and the F# upgrade page do this, and `WolverineHowToTest` and `FSharpHowToTest` compare each fence with those lines.

CI runs `dotnet fallout VerifyDocsSnippets`. It fails when a page names a snippet that does not exist, when a marker is empty, and when the committed markdown does not match the samples.

### Package readmes

`src/<Project>/README.md` is what nuget.org shows on the package page. It is not a documentation page: nuget.org renders plain CommonMark, so front matter, `:::tip` and relative links come out as literal text or 404. `PackageReadmeTest` fails on those, on a missing readme, and on a project that packs anything out of `docs/`.

Keep it short: what the package is, how to install it, the smallest useful example, and absolute links to the site. Its C# comes from the same snippets as the pages.

## Bugs and feature requests?

Please log a new issue in the GitHub repo.

## Other discussions

https://gitter.im/quartznet/quartznet and https://groups.google.com/forum/#!forum/quartznet

## Filing issues

Use the issue forms at https://github.com/quartznet/quartznet/issues/new/choose. Each form prompts
for the information we need to investigate, so please fill in every required field.

The fastest path to a fix is a minimal, runnable reproduction in a public GitHub repo we can clone —
isolated repros get triaged first. If your issue is a usage question, please use
[Discussions](https://github.com/quartznet/quartznet/discussions) or the
[`[quartz.net]` tag on Stack Overflow](https://stackoverflow.com/questions/tagged/quartz.net) instead.

Believe you have found a security vulnerability? Do **not** open a public issue. Use
[Security Advisories](https://github.com/quartznet/quartznet/security/advisories/new); see
[`SECURITY.md`](.github/SECURITY.md) for details.

## Contributing code and content

Make sure you can build the code. Familiarize yourself with the project workflow and our coding conventions. If you don't know what a pull request is read this article: https://help.github.com/articles/using-pull-requests.

Before submitting a feature or substantial code contribution please discuss it with the team and ensure it follows the product roadmap. Here's a list of blog posts that are worth reading before doing a pull request:

* [Open Source Contribution Etiquette](http://tirania.org/blog/archive/2010/Dec-31.html) by Miguel de Icaza
* [Don't "Push" Your Pull Requests](http://www.igvita.com/2011/12/19/dont-push-your-pull-requests/) by Ilya Grigorik.
* [10 tips for better Pull Requests](http://blog.ploeh.dk/2015/01/15/10-tips-for-better-pull-requests/) by Mark Seemann
* [How to write the perfect pull request](https://github.com/blog/1943-how-to-write-the-perfect-pull-request) by GitHub

Here's a few things you should always do when making changes to the code base:

**Commit/Pull Request Format**

```
Summary of the changes (Less than 80 chars)
 - Detail 1
 - Detail 2

#bugnumber (in this specific format)
```

**Tests**

-  Tests need to be provided for every bug/feature that is completed.
-  Tests only need to be present for issues that need to be verified by QA (e.g. not tasks).
-  If there is a scenario that is far too hard to test there does not need to be a test for it.
  - "Too hard" is determined by the team as a whole.
