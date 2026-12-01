using System.IO;
using FuelIntake.Core.Hosting;
using FuelIntake.Core.Storage;
using FuelIntake.SqlStore;

namespace FuelIntake.Desktop.Hosting;

/// <summary>
/// EXPERIMENT switch: with %LOCALAPPDATA%\FuelIntake\sql-experiment.json present, test clients ("_TEST " folders) are
/// saved to the DEV database instead of intake.json. Without the file (everyone, normally) nothing changes.
/// </summary>
internal static class SqlExperiment
{
    public static string SettingsPath => Path.Combine(StartupLog.AppDataFolder, SqlExperimentSettings.FileName);

    /// <summary>The store to use, and a label for the title bar when the experiment is on.</summary>
    public static (IClientStore Store, string? Label) Use(IClientStore folders, ICurrentUser user)
    {
        try
        {
            if (SqlExperimentSettings.TryLoad(SettingsPath) is not { } settings) return (folders, null);
            if (settings.ApplySchema)
                Task.Run(() => SqlSchema.ApplyAsync(settings.ConnectionString)).GetAwaiter().GetResult();
            var store = new SqlClientStore(folders, settings.ConnectionString, settings.SsnProtector(), user, Directory.Exists,
                log: m => StartupLog.Write("SQL experiment " + m));
            var cs = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(settings.ConnectionString);
            StartupLog.Write($"SQL experiment is on: test clients are saved to the DEV database ({cs.DataSource}, {cs.InitialCatalog})");
            return (store, "SQL experiment (DEV database, test clients only)");
        }
        catch (Exception ex)
        {
            StartupLog.Write("SQL experiment couldn't start; using intake.json as usual", ex);
            // the file is there, so someone expects the database: say plainly that it isn't being used
            return (folders, "SQL experiment NOT on: couldn't start, saving to intake.json (see the log)");
        }
    }
}
