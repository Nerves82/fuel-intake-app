using FuelIntake.Core.Activity;
using FuelIntake.Core.Contacts;
using FuelIntake.Core.Hosting;
using FuelIntake.Core.Model;
using FuelIntake.Core.Storage;
using FuelIntake.Core.Validation;

namespace FuelIntake.UI.Services;

/// <summary>Which screen is showing.</summary>
public enum Screen { Clients, Client, Household, Application, IncomeExpenses, FuelElectric, Review, Print, Check, Settings, Verify, StateReview, ExpeditedSF, BlankPaperwork, Access, Forms }

/// <summary>
/// The open client and everything the screens share: the record, calculated values, lists,
/// validation issues, and saving. One per window (desktop) or per browser connection (web).
/// Screens call <see cref="Changed"/> after every edit; the session recalculates and autosaves.
/// </summary>
public sealed class IntakeSession(IClientStore store, IListSource lists, ICurrentUser user, TimeProvider clock, IRecentClients recent,
    IClientApplications? applications = null) : IDisposable
{
    private CancellationTokenSource? saveDelay;

    public event Action? StateChanged;

    public Screen Screen { get; private set; } = Screen.Clients;
    public ClientFolderInfo? Folder { get; private set; }
    public IntakeRecord? Record { get; private set; }
    public IntakeCalculations? Calc { get; private set; }
    public IReadOnlyList<ValidationIssue> Issues { get; private set; } = [];

    public AgencySettings Settings { get; private set; } = new();
    public StaffDirectory Staff { get; private set; } = StaffDirectory.Empty;
    public VendorDirectory Vendors { get; private set; } = VendorDirectory.Empty;

    /// <summary>A one-off message for the user (e.g. a staff member was added to the Staff list).</summary>
    public string? Notice { get; private set; }
    public void DismissNotice() { Notice = null; Notify(); }
    public void ShowNotice(string text) { Notice = text; Notify(); }

    /// <summary>Another computer saved this client after we opened it; we stop saving to avoid overwriting their work.</summary>
    public bool SaveConflict { get; private set; }

    private string baseline = "";           // record as last saved, for the activity log
    private DateTimeOffset? loadedVersion;  // intake.json time when we last read or wrote it

    public bool HasUnsavedChanges { get; private set; }
    public DateTimeOffset? LastSaved { get; private set; }
    public string? SaveError { get; private set; }

    public DateOnly Today => DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
    public ICurrentUser User => user;

    /// <summary>Loads staff, vendors and settings. Call once at start-up.</summary>
    public async Task InitializeAsync()
    {
        Settings = await lists.GetSettingsAsync();
        Staff = await lists.GetStaffAsync();
        Vendors = await lists.GetVendorsAsync();
        Compliance = await lists.GetComplianceAsync();
        initialized = true;
    }

    private bool initialized;

    /// <summary>Agency-wide compliance standards (Warmth, Crisis Fuel…).</summary>
    public FuelIntake.Core.Compliance.ComplianceSettings Compliance { get; private set; } = FuelIntake.Core.Compliance.ComplianceSettings.Defaults();

    /// <summary>Unlocked with the passcode for this run of the app.</summary>
    public bool ComplianceUnlocked { get; set; }

    public async Task SaveComplianceAsync(FuelIntake.Core.Compliance.ComplianceSettings compliance)
    {
        await lists.SaveComplianceAsync(compliance);
        Compliance = compliance;
        Recalculate();
        Notify();
    }

    /// <summary>Which sub-tab the settings page opens on (0 staff, 1 vendors, 2 agency, 3 data folder).</summary>
    public int SettingsTab { get; set; }

    /// <summary>Opens the settings page on the data folder tab.</summary>
    public void GoToDataFolder()
    {
        SettingsTab = 3;
        Go(Screen.Settings);
    }

    /// <summary>
    /// Switches the client files folder: saves and closes the open client first (it belongs to the old
    /// folder), runs <paramref name="change"/>, then reloads the lists from the new folder.
    /// </summary>
    public async Task SwitchDataFolderAsync(Func<Task> change)
    {
        var screen = Screen;
        if (Record is not null) await CloseAsync();
        await change();
        await InitializeAsync();
        Screen = screen == Screen.Settings ? Screen.Settings : Screen.Clients;
        Notify();
    }

    public async Task SaveStaffAsync(IEnumerable<StaffMember> staff)
    {
        await lists.SaveStaffAsync(staff);
        await ReloadListsAsync();
    }

    public async Task SaveVendorsAsync(IEnumerable<Vendor> vendors)
    {
        await lists.SaveVendorsAsync(vendors);
        await ReloadListsAsync();
    }

    public async Task SaveSettingsAsync(AgencySettings settings)
    {
        await lists.SaveSettingsAsync(settings);
        await ReloadListsAsync();
    }

    private async Task ReloadListsAsync()
    {
        await InitializeAsync();
        Recalculate();
        Notify();
    }

    /// <summary>The field the next note will be about (set by a field's "add note" button).</summary>
    public NoteFieldRef? PendingNoteRef { get; private set; }

    /// <summary>A field to scroll to and highlight after the next render.</summary>
    public NoteFieldRef? PendingReveal { get; set; }

    /// <summary>Put the cursor in the note box after the next render.</summary>
    public bool FocusNoteBox { get; set; }

    public void StartNoteAbout(NoteFieldRef r)
    {
        PendingNoteRef = r;
        NotesOpen = true;
        FocusNoteBox = true;
        Notify();
    }

    public void ClearPendingNoteRef() { PendingNoteRef = null; Notify(); }

    /// <summary>Go to the field a note is about: switch tab, then scroll to it and highlight it.</summary>
    public void RevealField(NoteFieldRef r)
    {
        if (Enum.TryParse<Screen>(r.Screen, out var s)) Screen = s;
        PendingReveal = r;
        Notify();
    }

    /// <summary>Notes to highlight in the notes panel after the next render (set by a field's note marker).</summary>
    public IReadOnlyList<string>? HighlightNoteIds { get; set; }

    /// <summary>Opens the notes panel and highlights the notes about one field.</summary>
    public void ShowNotesAbout(NoteFieldRef r)
    {
        if (Record is null) return;
        var ids = ActivityLog.NotesAbout(Record, r.Screen, r.Key).Select(n => n.Id).ToList();
        if (ids.Count == 0) return;
        NotesOpen = true;
        HighlightNoteIds = ids;
        Notify();
    }

    /// <summary>The notes panel stays open (or closed) while moving between tabs.</summary>
    public bool NotesOpen
    {
        get => notesOpen;
        private set => notesOpen = value;
    }
    private bool notesOpen;

    public void ToggleNotes() { NotesOpen = !NotesOpen; Notify(); }

    // ---- Crisis Fuel rules panel (on the left; can be open alongside the notes on the right)

    /// <summary>
    /// The "?" rule help beside fields shows only when the open client's compliance standard (picked, or from its
    /// grant source) uses the Crisis Fuel rules.
    /// </summary>
    public bool ShowRuleHelp =>
        Record is not null && FuelIntake.Core.Compliance.ComplianceRules.Effective(Record, Compliance) is { UsesCrisisFuelRules: true };

    /// <summary>Extra input tabs for the open client: those its compliance standard (picked, or from the grant) adds.</summary>
    public IReadOnlyList<FuelIntake.Core.Compliance.InputTab> ExtraTabs =>
        Record is null ? [] : FuelIntake.Core.Compliance.InputTabs.For(Record, Compliance);

    /// <summary>The rules panel stays open (or closed) while moving between tabs.</summary>
    public bool RulesOpen { get; private set; }

    /// <summary>The rule to scroll to and highlight in the rules panel after the next render.</summary>
    public string? ActiveRule { get; set; }

    public void ToggleRules()
    {
        RulesOpen = !RulesOpen;
        Notify();
    }

    /// <summary>Opens the rules panel at one rule (the "?" beside a field, or an issue's rule link).</summary>
    public void OpenRule(string ruleId)
    {
        RulesOpen = true;
        ActiveRule = ruleId;
        Notify();
    }

    public async Task AddNoteAsync(string text, bool todo = false, DateOnly? due = null)
    {
        if (Record is null || string.IsNullOrWhiteSpace(text)) return;
        ActivityLog.AddNote(Record, Me, clock.GetLocalNow(), text, PendingNoteRef, todo, due);
        PendingNoteRef = null;
        HasUnsavedChanges = true;
        Notify();
        await SaveAsync();
    }

    /// <summary>Ticks a to-do done (or opens it again), saved at once.</summary>
    public async Task SetTodoDoneAsync(string noteId, bool done)
    {
        if (Record is null || !ActivityLog.SetTodoDone(Record, noteId, done, Me, clock.GetLocalNow())) return;
        HasUnsavedChanges = true;
        Notify();
        await SaveAsync();
    }

    public async Task DeleteNoteAsync(string noteId)
    {
        if (Record is null || !ActivityLog.DeleteNote(Record, noteId, Me, clock.GetLocalNow())) return;
        HasUnsavedChanges = true;
        Notify();
        await SaveAsync();
    }

    /// <summary>Records in the client's history that one of their documents was deleted, and saves.</summary>
    public async Task DocumentDeletedAsync(string fileName)
    {
        if (Record is null) return;
        ActivityLog.DocumentDeleted(Record, Me, clock.GetLocalNow(), fileName);
        HasUnsavedChanges = true;
        Notify();
        await SaveAsync();
    }

    /// <summary>A PDF with forms the client signs was saved: it waits for its signed copy.</summary>
    public async Task PrintedForSigningAsync(string fileName, IEnumerable<FuelIntake.Core.Packets.FormId> forms, int pages,
        int? printId = null, IReadOnlyList<FuelIntake.Core.Packets.PageRef?>? pageMap = null)
    {
        if (Record is null) return;
        FuelIntake.Core.Packets.Signing.Printed(Record, fileName, forms, pages, Me, clock.GetLocalNow(), printId, pageMap);
        HasUnsavedChanges = true;
        Notify();
        await SaveAsync();
    }

    /// <summary>Forms printed on the Forms tab for the client to sign (see <see cref="FuelIntake.Core.Packets.FormSheets"/>).</summary>
    public async Task FormsPrintedAsync(IEnumerable<(FuelIntake.Core.Packets.FormId Form, int Pages, string? Fingerprint)> forms, int printId)
    {
        if (Record is null) return;
        FuelIntake.Core.Packets.FormSheets.Printed(Record, forms, printId, Me, clock.GetLocalNow());
        HasUnsavedChanges = true;
        Notify();
        await SaveAsync();
    }

    /// <summary>A form's signed copy was saved as its own PDF.</summary>
    public async Task SignedFormAddedAsync(FuelIntake.Core.Packets.FormId form, string fileName, int pages, string? fingerprint, string? fromScan)
    {
        if (Record is null) return;
        FuelIntake.Core.Packets.FormSheets.Signed(Record, form, fileName, pages, fingerprint, fromScan, Me, clock.GetLocalNow());
        HasUnsavedChanges = true;
        Notify();
        await SaveAsync();
    }

    /// <summary>The client has the Expedited Seasonal Fuel tab.</summary>
    public bool HasExpedited => ExtraTabs.Any(t => t.Id == FuelIntake.Core.Compliance.InputTabs.ExpeditedSF);

    /// <summary>The signed copy took a PDF's place.</summary>
    public async Task SignedCopyAddedAsync(string fileName, int pages)
    {
        if (Record is null) return;
        FuelIntake.Core.Packets.Signing.Signed(Record, fileName, pages, Me, clock.GetLocalNow());
        HasUnsavedChanges = true;
        Notify();
        await SaveAsync();
    }

    /// <summary>Signed pages were put into a waiting PDF. True when it's now fully signed.</summary>
    public async Task<bool> SignedPagesAddedAsync(string fileName, IReadOnlyCollection<int> pages)
    {
        if (Record is null) return false;
        var done = FuelIntake.Core.Packets.SignedPages.Apply(Record, fileName, pages, Me, clock.GetLocalNow());
        HasUnsavedChanges = true;
        Notify();
        await SaveAsync();
        return done;
    }

    /// <summary>Staff say a waiting PDF's signatures are all in.</summary>
    public async Task MarkSignedAsync(string fileName)
    {
        if (Record is null) return;
        FuelIntake.Core.Packets.Signing.MarkSigned(Record, fileName, Me, clock.GetLocalNow());
        HasUnsavedChanges = true;
        Notify();
        await SaveAsync();
    }

    /// <summary>Whether the client has the 201SF tab (so their forms to sign include the 201SF).</summary>
    public bool HasStateReview => ExtraTabs.Any(t => t.Id == FuelIntake.Core.Compliance.InputTabs.Vermont201SF);

    public void Go(Screen screen)
    {
        Screen = screen;
        Notify();
    }

    public Task<IReadOnlyList<ClientFolderInfo>> ListClientsAsync() => store.ListClientsAsync();

    public Task<IReadOnlyList<RecentClient>> RecentClientsAsync() => recent.GetAsync();

    // ---- compliance badges in the clients list

    private readonly Dictionary<string, (DateTimeOffset? Modified, IntakeRecord? Record)> badgeCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim badgeGate = new(4);

    /// <summary>
    /// The compliance badge for a client in the list. Reads the client's intake.json once and keeps it until
    /// the file changes; works out the badge from the current compliance settings each time. Null when no
    /// standard applies or the file can't be read.
    /// </summary>
    public async Task<FuelIntake.Core.Compliance.ComplianceBadge?> BadgeAsync(ClientFolderInfo c) =>
        FuelIntake.Core.Compliance.ComplianceBadge.For(await PeekAsync(c), Compliance);

    /// <summary>The client's compliance and status badges for the clients list (one read of the record, cached).</summary>
    public async Task<(FuelIntake.Core.Compliance.ComplianceBadge? Compliance, FuelIntake.Core.Status.StatusBadge? Status, TodoSummary? Todos)> TagsAsync(ClientFolderInfo c)
    {
        var r = await PeekAsync(c);
        return (FuelIntake.Core.Compliance.ComplianceBadge.For(r, Compliance), FuelIntake.Core.Status.StatusBadge.For(r, Settings), TodoSummary.For(r, Today));
    }

    /// <summary>A client's record for the list's tags: the open one, a cached read while unchanged, or a fresh read.</summary>
    private async Task<IntakeRecord?> PeekAsync(ClientFolderInfo c)
    {
        if (!c.HasIntake) return null;
        if (Folder is not null && Record is not null && string.Equals(Folder.Id, c.Id, StringComparison.OrdinalIgnoreCase)) return Record;
        (DateTimeOffset? Modified, IntakeRecord? Record) hit;
        lock (badgeCache)
            if (badgeCache.TryGetValue(c.Id, out hit) && hit.Modified == c.LastModified) return hit.Record;
        IntakeRecord? r = null;
        await badgeGate.WaitAsync();
        try { r = await store.LoadAsync(c.Id); }
        catch { /* unreadable: no tags (opening it shows the problem) */ }
        finally { badgeGate.Release(); }
        lock (badgeCache) badgeCache[c.Id] = (c.LastModified, r);
        return r;
    }

    private async Task RememberAsync(ClientFolderInfo folder)
    {
        try { await recent.TouchAsync(folder, clock.GetLocalNow()); }
        catch { /* the recent list is a convenience; never block opening a client */ }
    }

    public async Task OpenAsync(ClientFolderInfo folder)
    {
        await CloseAsync();
        var loaded = await store.LoadAsync(folder.Id);
        var record = loaded ?? NewRecordFor(folder.DisplayName);
        Folder = folder;
        Record = record;
        HasUnsavedChanges = false;
        SaveError = null;
        SaveConflict = false;
        LastSaved = folder.LastModified;
        loadedVersion = await store.GetLastSavedAsync(folder.Id);
        baseline = ActivityLog.Snapshot(record);
        if (loaded is null) ActivityLog.RecordCreated(record, Me, clock.GetLocalNow());
        await AddSnapshotStaffAsync(record);
        await RememberAsync(folder);
        Recalculate();
        Screen = Screen.Client;
        Notify();
    }

    /// <summary>Creates (or reuses) the client's folder and opens it with a fresh record.</summary>
    /// <param name="complianceStandard">Starts the new record under this standard (blank = none, use the grant source's).
    /// An existing record's standard is only filled in when it has none.</param>
    public async Task CreateAsync(string first, string last, Func<string, string, DateOnly, IntakeRecord>? sample = null, string? complianceStandard = null)
    {
        await CloseAsync();
        var isTest = sample is not null;
        var lastForFolder = isTest ? ClientFolders.TestPrefix + last.Trim() : last.Trim();
        var folder = await store.CreateClientAsync(first.Trim(), lastForFolder);
        var existing = await store.LoadAsync(folder.Id);
        if (existing is not null && existing.IsTestData != isTest)
            throw new InvalidOperationException("That folder already holds a different kind of record (test vs real).");

        var record = existing ?? (isTest ? sample!(first.Trim(), last.Trim(), Today) : NewRecord(first.Trim(), last.Trim()));
        if (existing is null) StampStaff(record);
        if (FuelIntake.Core.Compliance.ComplianceBadge.ForNewClient(complianceStandard, Compliance) is { } standard
            && string.IsNullOrWhiteSpace(record.Application.ComplianceStandard))
            record.Application.ComplianceStandard = standard;
        Folder = folder;
        Record = record;
        SaveConflict = false;
        SaveError = null;
        loadedVersion = await store.GetLastSavedAsync(folder.Id);
        baseline = ActivityLog.Snapshot(record);
        if (existing is null) ActivityLog.RecordCreated(record, Me, clock.GetLocalNow());
        await RememberAsync(folder);
        Recalculate();
        Screen = Screen.Client;
        await SaveAsync();
    }

    /// <summary>
    /// "Start fuel application" from NEKCA CRM: opens the client's Crisis Fuel application, or starts one filled in from
    /// the shared client record (name, birth date, phone, email, address) and saves it, so the CRM shows it as started.
    /// </summary>
    public async Task OpenForSharedClientAsync(Guid clientId)
    {
        if (applications is null)
            throw new InvalidOperationException("Opening a NEKCA CRM client needs Fuel Intake on the database (clients kept without folders).");
        // a link can arrive while the app is still starting: the staff list and settings are needed for a new record
        if (!initialized) await InitializeAsync();
        var app = await applications.FindOrStartAsync(clientId);
        if (app.StartFrom is not { } d) { await OpenAsync(app.Folder); return; }

        await CloseAsync();
        var record = NewRecord(d.FirstName?.Trim() ?? "", d.LastName?.Trim() ?? "");
        record.IsTestData = d.IsTestData;
        record.Client.DateOfBirth = d.DateOfBirth;
        record.Client.Phone = d.Phone;
        record.Client.Email = d.Email;
        record.Client.AddressPhysical = d.Street;
        record.Client.City = d.Town;
        if (!string.IsNullOrWhiteSpace(d.State)) record.Client.State = d.State;
        record.Client.Zip = d.Zip;
        StampStaff(record);
        Folder = app.Folder;
        Record = record;
        SaveConflict = false;
        SaveError = null;
        loadedVersion = await store.GetLastSavedAsync(app.Folder.Id);
        baseline = ActivityLog.Snapshot(record);
        ActivityLog.RecordCreated(record, Me, clock.GetLocalNow());
        await RememberAsync(app.Folder);
        Recalculate();
        Screen = Screen.Client;
        await SaveAsync();
    }

    // ---- correcting a misspelled client name

    /// <summary>Hides the rename banner for the client that's open (until it's closed).</summary>
    public bool RenameDismissed { get; set; }

    /// <summary>
    /// The folder name the name on tab 1 calls for, when it differs from the folder's name (the name was
    /// corrected). Null while typing, when the names are blank, or when the folder isn't named "Last, First".
    /// </summary>
    public string? RenameSuggestion
    {
        get
        {
            if (Folder is null || Record is null || HasUnsavedChanges) return null;
            var first = Record.Client.FirstName?.Trim(); var last = Record.Client.LastName?.Trim();
            if (string.IsNullOrEmpty(first) || string.IsNullOrEmpty(last)) return null;
            var sep = Settings.FolderNameSeparator;
            if (ClientRename.ParseFolderName(Folder.DisplayName, sep) is not { } old) return null;
            var want = ClientRename.FolderNameFor(first, last, old.IsTest, sep);
            return want == Folder.DisplayName ? null : want;
        }
    }

    /// <summary>What renaming to the name on tab 1 would change (folder and files).</summary>
    public async Task<ClientRenamePlan?> PlanRenameAsync()
    {
        if (Folder is null || Record is null) return null;
        var files = await store.ListFilesAsync(Folder.Id);
        var plan = ClientRename.Plan(Folder.DisplayName, Record.Client.FirstName ?? "", Record.Client.LastName ?? "",
            files.Where(f => !f.EndsWith('\\')), Settings.FolderNameSeparator);
        if (plan is null || ClientRename.ParseFolderName(Folder.DisplayName, Settings.FolderNameSeparator) is not { } old) return plan;
        return plan with { Members = ClientRename.MatchingMembers(Record, old.Last, Record.Client.LastName ?? "") };
    }

    /// <summary>
    /// Renames the folder and the chosen files, logs it in the activity, and saves. Throws if the folder
    /// couldn't be renamed (nothing changed then).
    /// </summary>
    public async Task<ClientRenameResult> RenameClientAsync(ClientRenamePlan plan, IReadOnlyList<FileRename> files,
        IReadOnlyList<MemberRename>? members = null)
    {
        if (Folder is null || Record is null) throw new InvalidOperationException("No client is open.");
        if (HasUnsavedChanges) await SaveAsync();
        if (SaveConflict || SaveError is not null) throw new InvalidOperationException("Save the client first: " + SaveError);
        ClientRenameResult result;
        var membersRenamed = 0;
        saveDelay?.Cancel();
        await saveLock.WaitAsync();
        try
        {
            result = await store.RenameClientAsync(Folder.Id, plan.FolderTo, files);
            Folder = result.Folder;
            ActivityLog.RecordRename(Record, Me, clock.GetLocalNow(), plan.FolderFrom, plan.FolderTo, result.Renamed);
            // household members' last names: logged as ordinary edits when saved below
            membersRenamed = ClientRename.ApplyMembers(Record, members ?? []);
            HasUnsavedChanges = true;
        }
        finally
        {
            saveLock.Release();
        }
        Recalculate();
        await SaveAsync();
        await RememberAsync(Folder);
        var who = membersRenamed > 0 ? $" Updated the last name of {membersRenamed} household member{(membersRenamed == 1 ? "" : "s")}." : "";
        Notice = (result.Problems.Count == 0
            ? $"Renamed the folder to {plan.FolderTo}" + (result.Renamed.Count > 0 ? $" and {result.Renamed.Count} file{(result.Renamed.Count == 1 ? "" : "s")}." : ".")
            : $"Renamed the folder to {plan.FolderTo}. {result.Problems.Count} file{(result.Problems.Count == 1 ? "" : "s")} couldn't be renamed: " +
              string.Join("; ", result.Problems)) + who;
        Notify();
        return result;
    }

    // ---- paper applications

    /// <summary>The pending paper application on the approval page (Screen.Verify).</summary>
    public string? PendingImportId { get; private set; }

    public void OpenPendingImport(string id)
    {
        PendingImportId = id;
        Screen = Screen.Verify;
        Notify();
    }

    public void LeavePendingImport()
    {
        PendingImportId = null;
        Screen = Screen.Clients;
        Notify();
    }

    public const string FromPaperAction = "Created from a paper application";

    /// <summary>
    /// Makes the client from a fully checked paper application: a new folder under the confirmed name
    /// (never an existing client's), the intake from the confirmed values, and an activity entry saying
    /// who confirmed how many fields. Opens the new client on the Review tab.
    /// </summary>
    public async Task CreateFromPaperAsync(FuelIntake.Core.Import.PaperImport import)
    {
        var record = FuelIntake.Core.Import.PaperImportRules.Build(import, Today); // throws unless everything is checked
        var first = record.Client.FirstName!.Trim();
        var last = record.Client.LastName!.Trim();
        var folderName = ClientFolders.FolderName(first, last, Settings.FolderNameSeparator);
        var existing = await store.ListClientsAsync();
        if (existing.Any(c => string.Equals(c.DisplayName, folderName, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"There's already a client folder named \"{folderName}\". If it's the same person, open that client instead; otherwise correct the name.");

        await CloseAsync();
        var folder = await store.CreateClientAsync(first, last);
        if (await store.LoadAsync(folder.Id) is not null)
            throw new InvalidOperationException($"\"{folder.DisplayName}\" already has an intake. Open that client instead.");
        StampStaff(record);
        Folder = folder;
        Record = record;
        SaveConflict = false; SaveError = null; PendingImportId = null;
        loadedVersion = await store.GetLastSavedAsync(folder.Id);
        baseline = ActivityLog.Snapshot(record);
        var now = clock.GetLocalNow();
        ActivityLog.RecordCreated(record, Me, now);
        record.Activity.Add(new ActivityEntry
        {
            At = now, By = Me, Action = FromPaperAction,
            Changes = import.Fields.Where(f => f.ConfirmedBy is not null).GroupBy(f => f.ConfirmedBy!.Name)
                .Select(g => new FieldChange("Fields checked", null, $"{g.Key}: {g.Count()}")).ToList(),
        });
        HasUnsavedChanges = true;
        await RememberAsync(folder);
        Recalculate();
        Screen = Screen.Review;
        await SaveAsync();
    }

    public Task<IReadOnlyList<string>> ClientFilesAsync() =>
        Folder is null ? Task.FromResult<IReadOnlyList<string>>([]) : store.ListFilesAsync(Folder.Id);

    /// <summary>
    /// Deletes the open client's folder (to the Recycle Bin on the desktop) without saving first,
    /// then goes back to the client list with a notice.
    /// </summary>
    public async Task DeleteCurrentClientAsync()
    {
        if (Folder is null) return;
        var folder = Folder;
        saveDelay?.Cancel();
        await saveLock.WaitAsync(); // let a save in progress finish, and stop new ones
        try
        {
            await store.DeleteClientAsync(folder.Id);
            Folder = null; Record = null; Calc = null; Issues = []; Paths = null;
            HasUnsavedChanges = false; SaveConflict = false; SaveError = null;
        }
        finally
        {
            saveLock.Release();
        }
        Notice = $"Deleted {folder.DisplayName}. The folder is in the Recycle Bin if you need it back.";
        Screen = Screen.Clients;
        Notify();
    }

    public async Task CloseAsync()
    {
        if (Record is not null && HasUnsavedChanges && !SaveConflict) await SaveAsync();
        saveDelay?.Cancel();
        Folder = null; Record = null; Calc = null; Issues = []; Paths = null;
        SaveConflict = false; SaveError = null; Notice = null; RenameDismissed = false;
        Screen = Screen.Clients;
        Notify();
    }

    /// <summary>Call after any edit: recalculates, refreshes the screens and saves after a short pause.</summary>
    public void Changed()
    {
        if (Record is null) return;
        HasUnsavedChanges = true;
        Recalculate();
        Notify();
        ScheduleSave();
    }

    public async Task SaveAsync()
    {
        if (Record is null || Folder is null) return;
        saveDelay?.Cancel();
        await saveLock.WaitAsync();
        try
        {
            var onDisk = await store.GetLastSavedAsync(Folder.Id);
            if (onDisk is not null && loadedVersion is not null && onDisk > loadedVersion.Value.AddSeconds(1))
            {
                SaveConflict = true;
                SaveError = "Someone else saved this client after you opened it. Your latest changes were NOT saved. " +
                            "Note them down, close the client and open it again to see their changes.";
                Notify();
                return;
            }
            UpdateStaffSnapshot(Record);
            var now = clock.GetLocalNow();
            ActivityLog.Record(Record, Me, now, ActivityLog.Diff(baseline, ActivityLog.Snapshot(Record)));
            await store.SaveAsync(Folder.Id, Record);
            baseline = ActivityLog.Snapshot(Record);
            loadedVersion = await store.GetLastSavedAsync(Folder.Id);
            HasUnsavedChanges = false;
            SaveError = null;
            LastSaved = now;
        }
        catch (Exception ex)
        {
            SaveError = ex.Message;
        }
        finally
        {
            saveLock.Release();
        }
        Notify();
    }

    private readonly SemaphoreSlim saveLock = new(1, 1);

    /// <summary>The signed-in person, named as on the Staff list when they're on it.</summary>
    public StaffStamp Me =>
        Staff.FindByEmail(user.Email) is { } m ? new StaffStamp(m.Name, user.Email) : new StaffStamp(user.DisplayName, user.Email);

    /// <summary>Keeps a copy of the assigned staff member's details in the client file.</summary>
    private void UpdateStaffSnapshot(IntakeRecord r)
    {
        if (Staff.FindByName(r.Staff.StaffName) is { } m)
            r.Staff.StaffSnapshot = new StaffContact(m.Name, m.Initials, m.Phone, m.Email);
        else if (r.Staff.StaffSnapshot is { } s && !string.Equals(s.Name, r.Staff.StaffName?.Trim(), StringComparison.OrdinalIgnoreCase))
            r.Staff.StaffSnapshot = null; // staff changed to someone not on the list
    }

    /// <summary>When a client was filled out by someone not on this computer's Staff list, add them.</summary>
    private async Task AddSnapshotStaffAsync(IntakeRecord r)
    {
        if (r.Staff.StaffSnapshot is not { } s || string.IsNullOrWhiteSpace(s.Name) || Staff.FindByName(s.Name) is not null) return;
        try
        {
            await lists.SaveStaffAsync(Staff.Members.Append(new StaffMember(s.Name, s.Initials, s.Phone, s.Email)));
            Staff = await lists.GetStaffAsync();
            Notice = $"Added {s.Name} to your Staff list (from this client's file).";
        }
        catch (Exception ex)
        {
            Notice = $"This client was filled out by {s.Name}, who isn't on your Staff list (couldn't add them: {ex.Message}).";
        }
    }

    private void ScheduleSave()
    {
        if (SaveConflict) return;
        saveDelay?.Cancel();
        var cts = saveDelay = new CancellationTokenSource();
        _ = Task.Delay(TimeSpan.FromSeconds(2), cts.Token).ContinueWith(async t =>
        {
            if (!t.IsCanceled) await SaveAsync();
        }, TaskScheduler.Default);
    }

    private void Recalculate()
    {
        if (Record is null) return;
        Calc = new IntakeCalculations(Record, new CalculationContext(Settings, Staff, Vendors, Today, Compliance));
        Issues = IntakeValidator.Validate(Record, Calc, Today);
        Paths = new RecordPaths(Record);
    }

    /// <summary>Where each part of the open record is, so fields can find the issues about them.</summary>
    public RecordPaths? Paths { get; private set; }

    /// <summary>The most serious issue about the field at <paramref name="path"/>, or null.</summary>
    public ValidationIssue? IssueAt(string? path) => path is null ? null
        : Issues.Where(i => i.Path is { } p && RecordPaths.Matches(p, path)).OrderByDescending(i => i.Severity).FirstOrDefault();

    private IntakeRecord NewRecordFor(string folderName)
    {
        // "Last, First" → names; anything else → last name only
        var isTest = folderName.StartsWith(ClientFolders.TestPrefix, StringComparison.Ordinal);
        var name = isTest ? folderName[ClientFolders.TestPrefix.Length..] : folderName;
        var parts = name.Split(Settings.FolderNameSeparator, 2);
        var r = parts.Length == 2 ? NewRecord(parts[1], parts[0]) : NewRecord("", name);
        r.IsTestData = isTest;
        StampStaff(r);
        return r;
    }

    private IntakeRecord NewRecord(string first, string last)
    {
        var r = new IntakeRecord();
        r.Client.FirstName = first;
        r.Client.LastName = last;
        r.Staff.AppDate = Today;
        r.Household.Add(new HouseholdMember());
        return r;
    }

    /// <summary>Fills the staff name from the signed-in user, if they're on the Staff list.</summary>
    private void StampStaff(IntakeRecord r)
    {
        if (!string.IsNullOrWhiteSpace(r.Staff.StaffName)) return;
        var me = Staff.FindByEmail(user.Email) ?? Staff.FindByName(user.DisplayName);
        if (me is not null) r.Staff.StaffName = me.Name;
    }

    private void Notify() => StateChanged?.Invoke();

    public void Dispose() => saveDelay?.Cancel();
}
