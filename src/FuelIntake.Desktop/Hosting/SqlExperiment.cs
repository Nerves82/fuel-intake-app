using System.IO;
using FuelIntake.Core.Hosting;
using FuelIntake.Core.Storage;
using FuelIntake.SqlStore;

namespace FuelIntake.Desktop.Hosting;

/// <summary>
/// The database switch. Settings come from %LOCALAPPDATA%\FuelIntake\sql-experiment.json (this laptop only) or, failing
/// that, "_Fuel Intake Settings\database.json" in the client files folder (everyone using that folder: the switch-over).
/// With neither, nothing changes: intake.json and the settings folder, as before.
/// DEV puts test clients in the database; PROD puts real clients there (see DataGuard).
/// </summary>
internal static class SqlExperiment
{
    public sealed record Result(IClientStore Store, IListSource Lists, IDatabaseImport? Import, string? Label);

    public static string LocalSettingsPath => Path.Combine(StartupLog.AppDataFolder, SqlExperimentSettings.FileName);

    public static Result Use(LocalDataFolder dataFolder, IClientStore folders, IListSource folderLists, ICurrentUser user)
    {
        var teamPath = Path.Combine(dataFolder.SettingsFolder, SqlExperimentSettings.TeamFileName);
        try
        {
            var settings = SqlExperimentSettings.TryLoad(LocalSettingsPath) ?? SqlExperimentSettings.TryLoad(teamPath);
            if (settings is null) return new(folders, folderLists, null, null);

            if (settings.ApplySchema)
                Task.Run(() => SqlSchema.ApplyAsync(settings.ConnectionString)).GetAwaiter().GetResult();
            var ssns = Task.Run(() => settings.SsnProtectorAsync()).GetAwaiter().GetResult();
            var kind = settings.Kind;
            var store = new SqlClientStore(folders, settings.ConnectionString, ssns, user, Directory.Exists,
                log: m => StartupLog.Write("Database " + m), kind: kind);
            var dbLists = new SqlListSource(settings.ConnectionString, user);
            var cs = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(settings.ConnectionString);
            var target = $"{kind.ToString().ToUpperInvariant()} database {cs.InitialCatalog} on {cs.DataSource}";
            var import = new DatabaseImport(folders, store, folderLists, dbLists, target, m => StartupLog.Write("Database " + m));

            StartupLog.Write($"Database is on: {target}; " +
                (kind == DatabaseKind.Dev ? "test clients" : "real clients") + " are saved to it" +
                (settings.UseDatabaseLists ? "; lists come from the database" : ""));
            var label = kind == DatabaseKind.Dev ? "SQL experiment (DEV database, test clients only)" : "Database (PROD)";
            return new(store, settings.UseDatabaseLists ? dbLists : folderLists, import, label);
        }
        catch (Exception ex)
        {
            StartupLog.Write("Database couldn't start; using intake.json as usual", ex);
            // a settings file is there, so someone expects the database: say plainly that it isn't being used
            return new(folders, folderLists, null, "Database NOT on: couldn't start, saving to intake.json (see the log)");
        }
    }
}
