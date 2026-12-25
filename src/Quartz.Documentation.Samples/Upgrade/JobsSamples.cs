using System.Net;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Quartz.Documentation.Samples.Upgrade;

/// <summary>
/// Samples for docs/_content/docs/4.x/upgrade/jobs.md.
/// </summary>
public static class JobsSamples
{
    public static void Scope(HostApplicationBuilder builder)
    {
        #region sample_upgrade_jobs_scope

        builder.AddQuartz(q => q.ConfigureJobScope((scope, bundle, scheduler) =>
            CurrentTenant.Name.Value = bundle.Trigger.Key.Group));

        #endregion
    }

    public static void SmtpCredentials(HostApplicationBuilder builder)
    {
        #region sample_upgrade_jobs_smtp_credentials

        CredentialCache credentials = new();
        credentials.Add("smtp.example.com", 587, "Basic", new NetworkCredential(
            builder.Configuration["Smtp:User"],
            builder.Configuration["Smtp:Password"]));

        builder.Services.AddSingleton<ICredentialsByHost>(credentials);

        #endregion
    }

    public static class CurrentTenant
    {
        public static readonly AsyncLocal<string?> Name = new();
    }

    public sealed record Invoice(string Customer, string Subject);

    public sealed class SendInvoice : IJob
    {
        #region sample_upgrade_jobs_drain_old_data

        public ValueTask Execute(
            IJobExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            JobDataMap data = context.MergedJobDataMap;

            Invoice invoice = context.TryGetInput(out Invoice? input) && input is not null
                ? input
                : new Invoice(data.GetString("customer")!, data.GetString("subject")!);

            return Send(invoice, cancellationToken);
        }

        #endregion

        private static ValueTask Send(Invoice invoice, CancellationToken cancellationToken) => default;
    }
}
