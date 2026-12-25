using System.Net;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using Quartz.Jobs;

namespace Quartz.Documentation.Samples.Integrations;

/// <summary>
/// Samples for docs/_content/docs/4.x/integrations/quartz-jobs.md.
/// </summary>
public static class QuartzJobsSamples
{
    public static void Native(IHostApplicationBuilder builder)
    {
        #region sample_integrations_quartz_jobs_native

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

        #endregion
    }

    public static void DirectoryScan(IHostApplicationBuilder builder)
    {
        #region sample_integrations_quartz_jobs_directory_scan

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

        #endregion
    }

    public static void FileScanListener(IScheduler scheduler, IFileScanListener listener)
    {
        #region sample_integrations_quartz_jobs_file_scan_listener

        scheduler.Context["price-list"] = listener;

        #endregion
    }

    public static void SendMail(IHostApplicationBuilder builder, string smtpPassword)
    {
        #region sample_integrations_quartz_jobs_send_mail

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

        #endregion
    }

    #region sample_integrations_quartz_jobs_listener

    // InboxListener.cs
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

    #endregion

    public interface IImporter
    {
        ValueTask Import(string path, CancellationToken cancellationToken = default);
    }
}
