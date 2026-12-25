---
title: Ready-made jobs
description: Run a command, watch a folder or a file, or send mail on a schedule with the jobs of the Quartz.Jobs package.
moved_from: [/packages/quartz-jobs/]
---

`Quartz.Jobs` has jobs for a few common tasks, so that you only write the schedule.

```shell
dotnet add package Quartz.Jobs
```

| You want to | Job |
|---|---|
| Run a program or a shell command | [](api:Quartz.Jobs.NativeJob) |
| React to new, changed and deleted files in a folder | [](api:Quartz.Jobs.DirectoryScanJob) |
| React when one file changes | [](api:Quartz.Jobs.FileScanJob) |
| Send an e-mail | [](api:Quartz.Jobs.SendMailJob) |
| Run nothing, for a test or a [continuation](../triggers/continuations.md) to hang on | [](api:Quartz.Jobs.NoOpJob) |

Each has an options type and a `Using…Options` method, which store the options in the [job data](../jobs/data.md). The keys in the tables below are for schedules made elsewhere, such as in a [JSON file](../configuration/schedule-files.md) or the dashboard.

## Who may schedule these jobs {#security}

:::caution[NativeJob runs any command]
It runs with the rights of your app. Anyone who can schedule a job through the HTTP API or the dashboard can name `NativeJob` as its type, also if you never use it. `Quartz.Plugins` brings the package too.
:::

- Require authorization on the [HTTP API](../http-api/index.md) and the [dashboard](../dashboard/index.md), and make them read-only for people who only look.
- Set `IsJobTypeAllowed` on both, to accept only your own job types. The HTTP API and the dashboard each have their own setting.
- Protect the database and the schedule files. Whoever can write there can schedule a command too.
- `SendMailJob` sends any text, from and to any address, over any mail server that the job data names.
- Never build `Command` or `Parameters` from user input.

[Security](../operations/security.md) has the full list.

## Run a command

<!-- snippet: sample_integrations_quartz_jobs_native -->
```csharp
builder.AddQuartz(q => q.ScheduleJob<NativeJob>(
    trigger => trigger
        .WithIdentity("nightly-backup")
        .WithCronSchedule("0 0 2 * * ?"),
    job => job.UsingNativeJobOptions(new NativeJobOptions
    {
        Command = "/opt/backup/run.sh",
        Parameters = "--full",
        ConsumeStreams = true,
    })));
```
<!-- endSnippet -->

| Option | Key | Default |
|---|---|---|
| `Command` | `command` | Required |
| `Parameters` | `parameters` | None |
| `WorkingDirectory` | `workingDirectory` | That of your app |
| `WaitForProcess` | `waitForProcess` | `true` |
| `ConsumeStreams` | `consumeStreams` | `false` |

- **Shell:** the command runs through `cmd.exe /C` on Windows and `/bin/sh -c` on Linux. On other systems it is started directly.
- **Exit code:** it becomes the result of the run. A code other than zero does not fail the job. If you need a failure, and with it a retry, write a small job that starts the process and throws.
- **Output:** with `ConsumeStreams`, standard output is logged as information and standard error as a warning.
- **Stopping:** canceling the run ends the process and its children.
- **Not waiting:** with `WaitForProcess = false` the run ends at once and its result is `-1`.

## Watch a folder

<!-- snippet: sample_integrations_quartz_jobs_directory_scan -->
```csharp
builder.Services.AddSingleton<IDirectoryScanListener, InboxListener>();

builder.AddQuartz(q => q.ScheduleJob<DirectoryScanJob>(
    trigger => trigger
        .WithIdentity("scan-inbox")
        .WithSimpleSchedule(TimeSpan.FromMinutes(1)),
    job => job.UsingDirectoryScanOptions(new DirectoryScanOptions
    {
        Directories = ["/var/spool/inbox"],
        SearchPattern = "*.csv",
        ScanListenerName = nameof(InboxListener),
    })));
```
<!-- endSnippet -->

The listener gets the files:

<!-- snippet: sample_integrations_quartz_jobs_listener -->
```csharp title="InboxListener.cs"
public sealed class InboxListener(IImporter importer) : IDirectoryScanListener
{
    public async ValueTask FilesUpdatedOrAdded(
        IReadOnlyCollection<FileInfo> updatedFiles,
        CancellationToken cancellationToken = default)
    {
        foreach (FileInfo file in updatedFiles)
        {
            await importer.Import(file.FullName, cancellationToken);
        }
    }

    public ValueTask FilesDeleted(
        IReadOnlyCollection<FileInfo> deletedFiles,
        CancellationToken cancellationToken = default)
    {
        return ValueTask.CompletedTask;
    }
}
```
<!-- endSnippet -->

`ScanListenerName` is the name of the listener's class, or the key of a keyed service. Register the listener as `IDirectoryScanListener`, not as its own class, or the job does not find it.

| Option | Key | Default |
|---|---|---|
| `Directories` | `DIRECTORY_NAMES`, separated by `;` | Required, or a provider |
| `DirectoryProviderName` | `DIRECTORY_PROVIDER_NAME` | None |
| `ScanListenerName` | `DIRECTORY_SCAN_LISTENER_NAME` | Required |
| `SearchPattern` | `SEARCH_PATTERN` | `*` |
| `IncludeSubDirectories` | `INCLUDE_SUB_DIRECTORIES` | `false` |
| `MinimumUpdateAge` | `MINIMUM_UPDATE_AGE`, in milliseconds | 5 seconds |

- The first scan reports every file that is already there.
- A file is reported once it has not changed for `MinimumUpdateAge`. Raise it if files are written slowly.
- The job keeps the list of files it has seen in its job data. Give a folder with many thousands of files a job of your own.
- To choose the folders at run time, put an [](api:Quartz.Jobs.IDirectoryProvider) in `scheduler.Context` and name its key in `DirectoryProviderName`.

## Watch one file

`FileScanJob` calls an [](api:Quartz.Jobs.IFileScanListener) when the file's time of change moves. It finds the listener only in the scheduler's context, so add it before the scheduler starts:

<!-- snippet: sample_integrations_quartz_jobs_file_scan_listener -->
```csharp
scheduler.Context["price-list"] = listener;
```
<!-- endSnippet -->

| Option | Key | Default |
|---|---|---|
| `FileName` | `FILE_NAME` | Required |
| `ScanListenerName` | `FILE_SCAN_LISTENER_NAME` | Required |
| `MinimumUpdateAge` | `MINIMUM_UPDATE_AGE`, in milliseconds | 5 seconds |

- The first check only notes the time and does not call the listener.
- A missing file is logged and skipped.
- A change is reported once the file has not changed for `MinimumUpdateAge` (4.11 and later). Before 4.11 the listener can be called while the file is still being written.

## Send mail

<!-- snippet: sample_integrations_quartz_jobs_send_mail -->
```csharp
CredentialCache credentials = new();
credentials.Add(
    "smtp.example.com",
    587,
    "Basic",
    new NetworkCredential("mailer", smtpPassword));

builder.Services.AddSingleton<ICredentialsByHost>(credentials);

builder.AddQuartz(q => q.ScheduleJob<SendMailJob>(
    trigger => trigger
        .WithIdentity("weekly-reminder")
        .WithCronSchedule("0 0 9 ? * MON"),
    job => job.UsingSendMailOptions(new SendMailOptions
    {
        SmtpHost = "smtp.example.com",
        SmtpPort = 587,
        EnableSsl = true,
        Sender = "scheduler@example.com",
        Recipient = "team@example.com",
        Subject = "Time sheets",
        Message = "Please fill in your time sheet today.",
    })));
```
<!-- endSnippet -->

| Option | Key | Default |
|---|---|---|
| `SmtpHost` | `smtp_host` | Required |
| `SmtpPort` | `smtp_port` | 25 |
| `EnableSsl` | `smtp_enable_ssl` | `false` |
| `Sender`, `Recipient` | `sender`, `recipient` | Required |
| `CcRecipient`, `ReplyTo` | `cc_recipient`, `reply_to` | None |
| `Subject`, `Message` | `subject`, `message` | Required |
| `Encoding` | `encoding` | That of the mail client |

:::caution[Passwords]
Register the credentials in the container, as above, and never in job data, which is stored as readable text. Use a `CredentialCache`: it ties the password to one host, so a job that names another host does not get it. A plain `NetworkCredential` is refused, and the job fails. For a host without an entry the mail is sent without signing in.
:::

For attachments or HTML, derive from `SendMailJob` and override `BuildMessage`. Override `Send` to use another mail library.

## Retries

`NativeJob` and `SendMailJob` do not take the scheduler's default retry policy, because a second run could repeat a command or a mail that already worked. If that is safe for yours, set a [retry policy](../jobs/retries.md) on the trigger.

## Next

- [Write a job](../jobs/index.md) of your own
- [Stop a running job](../jobs/stop.md)
- [Plugins](plugins.md)
