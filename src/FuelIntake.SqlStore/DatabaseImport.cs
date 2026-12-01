using FuelIntake.Core.Model;
using FuelIntake.Core.Storage;

namespace FuelIntake.SqlStore;

/// <summary>
/// The import: every client folder that belongs in this database (DEV: test clients; PROD: real clients), plus staff,
/// vendors, settings and compliance standards. Never overwrites, never deletes; the folders stay as they are.
/// <list type="bullet">
/// <item>Records only (<see cref="SqlClientStore"/>, folders still in use): each intake.json.</item>
/// <item>Everything (<see cref="DatabaseClientStore"/>, no folders): each intake.json and every file in the folder,
/// and folders without an intake.json too. intake.json itself isn't copied as a file (its SSNs are in clear).</item>
/// </list>
/// </summary>
public sealed class DatabaseImport : IDatabaseImport
{
    private readonly IClientStore folders;
    private readonly IListSource folderLists;
    private readonly SqlListSource databaseLists;
    private readonly Action<string>? log;
    private readonly DatabaseKind kind;
    private readonly Func<string, CancellationToken, Task<bool>> has;
    private readonly Func<ClientFolderInfo, IntakeRecord?, IReadOnlyList<string>, CancellationToken, Task> copy;
    private readonly bool copiesFiles;

    /// <summary>Records only: the folders stay in use for files.</summary>
    public DatabaseImport(IClientStore folders, SqlClientStore database, IListSource folderLists, SqlListSource databaseLists,
        string target, Action<string>? log = null)
    {
        (this.folders, this.folderLists, this.databaseLists, Target, this.log) = (folders, folderLists, databaseLists, target, log);
        kind = database.Kind;
        has = (id, ct) => database.HasRecordAsync(id, ct);
        copy = (c, record, _, ct) => database.ImportAsync(c.Id, record!, ct);
    }

    /// <summary>Everything: records, folders without records, and their files (read with <paramref name="readFile"/>(folder id, file name)).</summary>
    public DatabaseImport(IClientStore folders, DatabaseClientStore database, Func<string, string, CancellationToken, Task<byte[]>> readFile,
        IListSource folderLists, SqlListSource databaseLists, string target, Action<string>? log = null)
    {
        (this.folders, this.folderLists, this.databaseLists, Target, this.log) = (folders, folderLists, databaseLists, target, log);
        kind = database.Kind;
        copiesFiles = true;
        has = (id, ct) => database.HasClientAsync(SqlClientStore.FolderNameOf(id), ct);
        copy = (c, record, files, ct) => database.ImportAsync(SqlClientStore.FolderNameOf(c.Id), record, files, (f, t) => readFile(c.Id, f, t), ct);
    }

    public string Target { get; }

    public bool IsProduction => kind == DatabaseKind.Prod;

    /// <summary>The folder's files to copy: not intake.json (its values go in as the record) or its temp copies.</summary>
    public static bool IsCopiedFile(string name) =>
        !name.EndsWith('\\') && !name.EndsWith('/')
        && !name.StartsWith(ClientFolders.IntakeFileName, StringComparison.OrdinalIgnoreCase);

    public async Task<ImportReport> RunAsync(bool dryRun, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var problems = new List<ImportProblem>();
        int notHere = 0, noRecord = 0, already = 0, copied = 0, filesCopied = 0;

        var clients = await folders.ListClientsAsync(ct);
        for (var i = 0; i < clients.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var c = clients[i];
            var folder = SqlClientStore.FolderNameOf(c.Id);
            progress?.Report($"Client {i + 1} of {clients.Count}");
            if (!DataGuard.UsesDatabase(kind, folder)) { notHere++; continue; }
            if (await has(c.Id, ct)) { already++; continue; }
            try
            {
                var record = await folders.LoadAsync(c.Id, ct);
                if (record is null)
                {
                    noRecord++;
                    if (!copiesFiles) continue;   // records only: nothing to copy
                }
                else if (DataGuard.Problem(kind, folder, record) is { } problem)
                {
                    problems.Add(new(c.DisplayName, problem));
                    continue;
                }
                IReadOnlyList<string> files = [];
                if (copiesFiles)
                {
                    var all = await folders.ListFilesAsync(c.Id, ct);
                    files = all.Where(IsCopiedFile).ToList();
                    foreach (var sub in all.Where(n => n.EndsWith('\\') || n.EndsWith('/')))
                        problems.Add(new(c.DisplayName, $"The subfolder {sub.TrimEnd('\\', '/')} isn't copied: move its files up into the client folder (or copy them in by hand later)."));
                }
                if (!dryRun) await copy(c, record, files, ct);
                copied++;
                filesCopied += files.Count;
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

        var report = new ImportReport(dryRun, clients.Count, notHere, noRecord, already, copied, listsCopied, listsThere, problems,
            copiesFiles, filesCopied);
        // counts only: no client names in the log
        log?.Invoke($"import {(dryRun ? "dry run" : "run")} ({kind}{(copiesFiles ? ", with files" : "")}): {report.Folders} folders, {report.Copied} copied, " +
                    $"{report.FilesCopied} files, {report.AlreadyInDatabase} already there, {report.NotForThisDatabase} not for this database, " +
                    $"{report.NoRecord} without intake.json, {report.Problems.Count} problems; lists copied: {string.Join(", ", listsCopied)}");
        return report;
    }
}
