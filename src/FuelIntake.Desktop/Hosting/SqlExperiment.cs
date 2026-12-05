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
    public sealed record Result(IClientStore Store, IListSource Lists, IFileOutput Files, IDatabaseImport? Import, string? Label,
        ClientStorage? Storage = null, IDeidentifiedCopy? Copy = null, IDatabaseSwitch? Switch = null);

    /// <summary>
    /// %LOCALAPPDATA%\FuelIntake\dev-copy.json: optional, a different DEV database for the copy (same shape as a DEV
    /// sql-experiment.json). Without it the copy goes to the built-in DEV database, the one the switch uses.
    /// </summary>
    public static string DevCopySettingsPath => Path.Combine(StartupLog.AppDataFolder, "dev-copy.json");

    /// <summary>The de-identified PROD → DEV copy, while this computer is on PROD.</summary>
    private static IDeidentifiedCopy? DevCopy(SqlExperimentSettings prod, ICurrentUser user)
    {
        if (prod.Kind != DatabaseKind.Prod) return null;
        try
        {
            var devSettings = SqlExperimentSettings.TryLoad(DevCopySettingsPath, StartupLog.AppDataFolder)
                              ?? SqlExperimentSettings.Development(StartupLog.AppDataFolder);
            if (devSettings.Kind != DatabaseKind.Dev) throw new InvalidOperationException("dev-copy.json must be the DEV database (\"database\": \"DEV\").");
            var devSsns = Task.Run(() => devSettings.SsnProtectorAsync()).GetAwaiter().GetResult();
            var copy = new DeidentifiedCopy(prod.ConnectionString, devSettings.ConnectionString, devSsns, () => user.DisplayName);
            StartupLog.Write("De-identified copy available: " + copy.Description);
            return copy;
        }
        catch (Exception ex)
        {
            StartupLog.Write("De-identified copy not available", ex);
            return null;
        }
    }

    public static string LocalSettingsPath => Path.Combine(StartupLog.AppDataFolder, SqlExperimentSettings.FileName);

    /// <summary>Temporary copies of database clients' files, for opening and attaching (cleared at every start).</summary>
    public static string FileCachePath => Path.Combine(StartupLog.AppDataFolder, "open-files");

    public static Result Use(LocalDataFolder dataFolder, IClientStore folders, IListSource folderLists, IFileOutput folderFiles, ICurrentUser user)
    {
        var teamPath = Path.Combine(dataFolder.SettingsFolder, SqlExperimentSettings.TeamFileName);
        SqlExperimentSettings? settings = null;
        try
        {
            settings = SqlExperimentSettings.TryLoad(LocalSettingsPath, StartupLog.AppDataFolder)
                           ?? SqlExperimentSettings.TryLoad(teamPath, StartupLog.AppDataFolder);
            if (settings is null) return new(folders, folderLists, folderFiles, null, null);
            // one remembered Microsoft sign-in for the database, Key Vault and storage
            SignIn.UseRemembered(Path.Combine(StartupLog.AppDataFolder, "signin-account.json"), m => StartupLog.Write("Database " + m));

            if (settings.ApplySchema)
            {
                // a sleeping database shouldn't switch the app off the database: the screens wait for it to wake,
                // and the schema is applied at the next start
                try { Task.Run(() => SqlSchema.ApplyAsync(settings.ConnectionString)).GetAwaiter().GetResult(); }
                catch (StorageUnavailableException ex) { StartupLog.Write("Database schema not checked this time (the database isn't available yet)", ex); }
                // DEV brings its tables up to date at every start; someone without the rights to do that still gets in
                catch (Exception ex) when (settings.Kind == DatabaseKind.Dev) { StartupLog.Write("DEV database tables not updated this time", ex); }
            }
            var ssns = Task.Run(() => settings.SsnProtectorAsync()).GetAwaiter().GetResult();
            var kind = settings.Kind;
            void Log(string m) => StartupLog.Write("Database " + m);
            var dbLists = new SqlListSource(settings.ConnectionString, user);
            var cs = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(settings.ConnectionString);
            var target = $"{kind.ToString().ToUpperInvariant()} database {cs.InitialCatalog} on {cs.DataSource}";
            var lists = settings.ListsFromDatabase ? (IListSource)dbLists : folderLists;
            var dbSwitch = new DatabaseSwitch(LocalSettingsPath, kind);

            if (Task.Run(() => settings.FilesAsync()).GetAwaiter().GetResult() is { } blobs)
            {
                // no client folders: the list, records and files are all in Azure
                var repo = new CaseRepository(settings.ConnectionString, ssns, () => user.DisplayName);
                var store = new DatabaseClientStore(folders, repo, blobs, kind,
                    async ct => (await dbLists.GetSettingsAsync(ct)).FolderNameSeparator, Log, LocalBackup.Write);
                DatabaseFileOutput.ClearCache(FileCachePath);
                var files = new DatabaseFileOutput(folderFiles, store, FileCachePath);
                var import = new DatabaseImport(folders, store, (folder, name, ct) => File.ReadAllBytesAsync(Path.Combine(folder, name), ct),
                    folderLists, dbLists, target, Log);
                StartupLog.Write($"Database is on: {target}; " + (kind == DatabaseKind.Dev ? "test clients" : "real clients") +
                                 " and their files are kept there (no client folders); lists come from the database");
                var label = kind == DatabaseKind.Dev ? "DEV database (test clients only)" : "Database (PROD)";
                var storage = kind == DatabaseKind.Dev
                    ? new ClientStorage("the DEV database (made-up test clients only)", "Real clients")
                    : new ClientStorage("the NEKCA database", "Practice clients");
                return new(store, lists, files, import, label, storage, DevCopy(settings, user), dbSwitch);
            }

            var hybrid = new SqlClientStore(folders, settings.ConnectionString, ssns, user, Directory.Exists, log: Log, kind: kind);
            var recordsImport = new DatabaseImport(folders, hybrid, folderLists, dbLists, target, Log);
            StartupLog.Write($"Database is on: {target}; " +
                (kind == DatabaseKind.Dev ? "test clients" : "real clients") + " are saved to it" +
                (settings.ListsFromDatabase ? "; lists come from the database" : ""));
            var hybridLabel = kind == DatabaseKind.Dev ? "SQL experiment (DEV database, test clients only)" : "Database (PROD)";
            return new(hybrid, lists, folderFiles, recordsImport, hybridLabel, Copy: DevCopy(settings, user), Switch: dbSwitch);
        }
        catch (Exception ex)
        {
            StartupLog.Write("Database couldn't start; using intake.json as usual", ex);
            // a settings file is there, so someone expects the database: say plainly that it isn't being used
            // the switch stays, so a database that can't be reached (say DEV, without access) can be switched away from
            return new(folders, folderLists, folderFiles, null, "Database NOT on: couldn't start, saving to intake.json (see the log)",
                Switch: settings is null ? null : new DatabaseSwitch(LocalSettingsPath, settings.Kind));
        }
    }
}
