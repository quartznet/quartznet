using Microsoft.Extensions.Hosting;

namespace Quartz.Documentation.Samples.Configuration;

/// <summary>
/// Samples for docs/_content/docs/4.x/configuration/schedule-files.md.
/// </summary>
public static class ScheduleFilesSamples
{
    public static void AFileOfItsOwn(IHostApplicationBuilder builder)
    {
        #region sample_configuration_schedule_files_json

        // Program.cs
        builder.AddQuartz(q => q.UseJsonSchedulingConfiguration(options =>
        {
            options.Files.Add("~/quartz_jobs.json");
            options.ScanInterval = TimeSpan.FromMinutes(1);
            options.FailOnSchedulingError = true;
        }));

        #endregion
    }

    public static void Xml(IHostApplicationBuilder builder)
    {
        #region sample_configuration_schedule_files_xml

        // Program.cs
        builder.AddQuartz(q => q.UseXmlSchedulingConfiguration(options =>
        {
            options.Files.Add("~/quartz_jobs.xml");
            options.FailOnSchedulingError = true;
        }));

        #endregion
    }
}
