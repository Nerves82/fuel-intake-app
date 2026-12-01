using FuelIntake.Core.Storage;

namespace FuelIntake.SqlStore;

/// <summary>
/// The import: every client folder's intake.json that belongs in this database (DEV: test clients; PROD: real clients),
/// plus staff, vendors, settings and compliance standards. Never overwrites, never deletes; intake.json stays as a copy.
/// </summary>
public sealed class DatabaseImport(
    IClientStore folders,
    SqlClientStore database,
    IListSource folderLists,
    SqlListSource databaseLists,
    string target,
    Action<string>? log = null) : IDatabaseImport
{
    public string Target => target;

    public bool IsProduction => database.Kind == DatabaseKind.Prod;

    public async Task<ImportReport> RunAsync(bool dryRun, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var problems = new List<ImportProblem>();
        int notHere = 0, noRecord = 0, already = 0, copied = 0;

        var clients = await folders.ListClientsAsync(ct);
        for (var i = 0; i < clients.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var c = clients[i];
            progress?.Report($"Client {i + 1} of {clients.Count}");
            if (!database.BelongsInDatabase(c.Id)) { notHere++; continue; }
            if (await database.HasRecordAsync(c.Id, ct)) { already++; continue; }
            try
            {
                var record = await folders.LoadAsync(c.Id, ct);
                if (record is null) { noRecord++; continue; }
                if (DataGuard.Problem(database.Kind, SqlClientStore.FolderNameOf(c.Id), record) is { } problem)
                {
                    problems.Add(new(c.DisplayName, problem));
                    continue;
                }
                if (!dryRun) await database.ImportAsync(c.Id, record, ct);
                copied++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                problems.Add(new(c.DisplayName, ex.Message));
            }
        }

        var existing = await databaseLists.ExistingAsync(ct);
        var listsCopied = new List<string>();
        var listsThere = new List<string>();
        foreach (var name in SqlListSource.Names)
        {
            if (existing.Contains(name)) { listsThere.Add(name); continue; }
            if (!dryRun)
            {
                switch (name)
                {
                    case "staff": await databaseLists.SaveStaffAsync((await folderLists.GetStaffAsync(ct)).Members, ct); break;
                    case "vendors": await databaseLists.SaveVendorsAsync((await folderLists.GetVendorsAsync(ct)).Vendors, ct); break;
                    case "settings": await databaseLists.SaveSettingsAsync(await folderLists.GetSettingsAsync(ct), ct); break;
                    case "compliance": await databaseLists.SaveComplianceAsync(await folderLists.GetComplianceAsync(ct), ct); break;
                }
            }
            listsCopied.Add(name);
        }

        var report = new ImportReport(dryRun, clients.Count, notHere, noRecord, already, copied, listsCopied, listsThere, problems);
        // counts only: no client names in the log
        log?.Invoke($"import {(dryRun ? "dry run" : "run")} ({database.Kind}): {report.Folders} folders, {report.Copied} copied, " +
                    $"{report.AlreadyInDatabase} already there, {report.NotForThisDatabase} not for this database, {report.NoRecord} without intake.json, " +
                    $"{report.Problems.Count} problems; lists copied: {string.Join(", ", listsCopied)}");
        return report;
    }
}
