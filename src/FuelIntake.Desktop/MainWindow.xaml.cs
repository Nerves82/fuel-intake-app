using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using FuelIntake.Core.Hosting;
using FuelIntake.Core.Model;
using FuelIntake.Core.Storage;
using FuelIntake.Desktop.Hosting;
using FuelIntake.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Web.WebView2.Core;

namespace FuelIntake.Desktop;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        var services = new ServiceCollection();
        services.AddWpfBlazorWebView();
#if DEBUG
        services.AddBlazorWebViewDeveloperTools();
#endif
        // Phase 1 implementations of the Core interfaces (phase 2 swaps these for Microsoft 365 versions).
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        // the chosen folder lives in LocalAppData, so new versions open the same one; Documents until one is chosen
        dataFolder = new LocalDataFolder(Path.Combine(StartupLog.AppDataFolder, "data-folder.json"),
            Path.Combine(documents, new AgencySettings().ClientsRootFolderName), Dispatcher, () => this);
        var lists = new LocalListSource(dataFolder);
        services.AddSingleton<IDataFolder>(dataFolder);
        var currentUser = new WindowsCurrentUser();
        // the database (off unless a database settings file exists): see SqlExperiment
        var activeLists = new ListSourceRef(lists);
        var database = SqlExperiment.Use(dataFolder, new LocalFolderClientStore(dataFolder, activeLists), lists, new LocalFileOutput(), currentUser);
        activeLists.Target = database.Lists;
        var sqlLabel = database.Label;
        services.AddSingleton<IListSource>(database.Lists);
        services.AddSingleton<IClientStore>(database.Store);
        if (database.Import is not null) services.AddSingleton<IDatabaseImport>(database.Import);
        if (database.Storage is not null) services.AddSingleton(database.Storage);
        if (database.Copy is not null) services.AddSingleton<IDeidentifiedCopy>(database.Copy);
        if (database.Switch is not null) services.AddSingleton<IDatabaseSwitch>(database.Switch);
        if (database.Store is IClientApplications applications) services.AddSingleton(applications);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IRecentClients>(new LocalRecentClients(Path.Combine(StartupLog.AppDataFolder, "recent-clients.json")));
        services.AddSingleton<FuelIntake.Core.TestData.ITestDataSets>(new LocalTestDataSets(dataFolder));
        services.AddSingleton<FuelIntake.Core.Import.IPendingImports>(new LocalPendingImports(dataFolder, database.Files));
        services.AddSingleton<FuelIntake.Core.Import.IFilePicker>(new LocalFilePicker(Dispatcher, () => this));
        // PaddleOCR (models in the app folder), falling back to Windows' text recognition if it can't load
        services.AddSingleton<FuelIntake.Core.Import.IScanReader>(new PaddleScanReader(new WindowsScanReader()));
        services.AddSingleton<IntakeSession>();
        services.AddSingleton<FuelIntake.UI.Printing.PacketRenderer>();
        // PDFs reuse the main window's WebView2 environment (a second, different environment on the same data folder is refused)
        services.AddSingleton<IPdfPrinter>(new WebView2PdfPrinter(Dispatcher, () => Blazor.WebView?.CoreWebView2?.Environment,
            Path.Combine(StartupLog.AppDataFolder, "WebView2-print")));
        services.AddSingleton<IFileOutput>(database.Files);
        services.AddSingleton<IEmailComposer>(new EmailComposer(Dispatcher));
        var uploads = new LocalUploadFolders();
        services.AddSingleton<FuelIntake.Core.Uploads.IUploadFolders>(uploads);
        services.AddSingleton<FuelIntake.Core.Uploads.IPdfMerger, FuelIntake.Pdf.PdfSharpMerger>();
        var clientFiles = LocalClientFilesFolders.Create(Dispatcher, StartupLog.AppDataFolder);
        services.AddSingleton<FuelIntake.Core.Documents.IClientFilesFolders>(clientFiles);
        services.AddSingleton<ClientFiles>();
        services.AddSingleton<FuelIntake.Core.Import.IPdfPageImages, WindowsPdfPageImages>();
        var printFiles = new LocalPrintFiles(StartupLog.AppDataFolder);
        printFiles.Clear();
        services.AddSingleton<FuelIntake.Core.Hosting.IPrintFiles>(printFiles);
        // GoEngage upload copies someone forgot to delete on an earlier day; client files folders unused for days
        _ = Task.Run(async () =>
        {
            try { await uploads.CleanUpOldAsync(DateOnly.FromDateTime(DateTime.Now)); }
            catch (Exception ex) { StartupLog.Write("Couldn't clean up old GoEngage upload folders.", ex); }
            try
            {
                var cleared = await clientFiles.CleanUpAsync(DateTimeOffset.Now);
                if (cleared > 0) StartupLog.Write($"Cleared {cleared} unused client files folder(s).");
            }
            catch (Exception ex) { StartupLog.Write("Couldn't clean up client files folders.", ex); }
        });
        services.AddSingleton<ICurrentUser>(currentUser);
        // the Fuel Team Vendor List in Microsoft Lists (Settings → Vendors), as the person using this computer
        services.AddSingleton<FuelIntake.Core.MicrosoftLists.IMicrosoftListConnector>(new MicrosoftListSignIn());
        services.AddSingleton<IAppLog, StartupLogWriter>();
        services.AddSingleton(BuildHostInfo(sqlLabel));
        foreach (var target in CheckTargets(dataFolder.Root))
            services.AddSingleton(target);

        provider = services.BuildServiceProvider();
        Resources.Add("services", provider);
        InitializeComponent();
        // scans of paper applications are shown from the client files folder under a fixed name
        Blazor.BlazorWebViewInitialized += (_, e) =>
        {
            MapScanFolder(e.WebView.CoreWebView2);
            EnableRightClick(e.WebView.CoreWebView2);
            NoAutofill(e.WebView.CoreWebView2);
        };
        dataFolder.Changed += () => Dispatcher.Invoke(() => MapScanFolder(Blazor.WebView?.CoreWebView2));
        Title = $"NEKCA Fuel Assistance Intake — v{provider.GetRequiredService<HostInfo>().AppVersion.Split(' ', '+')[0]}"
                + (sqlLabel is null ? "" : $" — {sqlLabel}");
        Closing += (_, _) => SavePending();
    }

    /// <summary>
    /// The built-in browser remembers what's typed into boxes and offers it again ("autofill"), which would keep
    /// clients' names and addresses in its own storage and suggest one client's details on another's file.
    /// </summary>
    private static void NoAutofill(Microsoft.Web.WebView2.Core.CoreWebView2? web)
    {
        if (web is null) return;
        try
        {
            web.Settings.IsGeneralAutofillEnabled = false;
            web.Settings.IsPasswordAutosaveEnabled = false;
        }
        catch (Exception ex)
        {
            StartupLog.Write("Couldn't turn off autofill", ex);
        }
    }

    /// <summary>
    /// The Blazor host turns the browser's right-click menu off outside development. Turn it back on for
    /// cut / copy / paste / spelling, minus the web-page items that make no sense in the app.
    /// </summary>
    private static void EnableRightClick(Microsoft.Web.WebView2.Core.CoreWebView2? web)
    {
        if (web is null) return;
        try
        {
            web.Settings.AreDefaultContextMenusEnabled = true;
            string[] drop = ["back", "forward", "reload", "saveAs", "print", "createQrCode", "share", "webCapture",
                             "inspectElement", "saveImageAs", "copyImageLocation", "openLinkInNewWindow", "saveLinkAs", "other"];
            web.ContextMenuRequested += (_, e) =>
            {
                var items = e.MenuItems;
                for (var i = items.Count - 1; i >= 0; i--)
                    if (drop.Contains(items[i].Name, StringComparer.OrdinalIgnoreCase)) items.RemoveAt(i);
                // tidy separators left at the ends or doubled up
                for (var i = items.Count - 1; i >= 0; i--)
                    if (items[i].Kind == Microsoft.Web.WebView2.Core.CoreWebView2ContextMenuItemKind.Separator
                        && (i == 0 || i == items.Count - 1 || items[i - 1].Kind == Microsoft.Web.WebView2.Core.CoreWebView2ContextMenuItemKind.Separator))
                        items.RemoveAt(i);
                if (items.Count == 0) e.Handled = true; // nothing useful to show
            };
        }
        catch (Exception ex)
        {
            StartupLog.Write("Couldn't turn on the right-click menu", ex);
        }
    }

    private void MapScanFolder(Microsoft.Web.WebView2.Core.CoreWebView2? web)
    {
        if (web is null) return;
        try
        {
            try { web.ClearVirtualHostNameToFolderMapping(LocalPendingImports.ViewHost); } catch (ArgumentException) { /* not mapped yet */ }
            if (Directory.Exists(dataFolder.Root))
                web.SetVirtualHostNameToFolderMapping(LocalPendingImports.ViewHost, dataFolder.Root,
                    Microsoft.Web.WebView2.Core.CoreWebView2HostResourceAccessKind.Allow);
        }
        catch (Exception ex)
        {
            StartupLog.Write("Couldn't set up showing scans", ex);
        }
    }

    /// <summary>
    /// "Start fuel application" in NEKCA CRM: brings the window forward and opens (or starts) that client's application.
    /// Any problem shows as the notice at the top of the app.
    /// </summary>
    public void OpenSharedClient(Guid clientId)
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        var session = provider.GetRequiredService<IntakeSession>();
        _ = Task.Run(async () =>
        {
            try
            {
                await session.OpenForSharedClientAsync(clientId);
                StartupLog.Write("Opened a NEKCA CRM client's application");
            }
            catch (Exception ex)
            {
                StartupLog.Write("Couldn't open the NEKCA CRM client", ex);
                session.ShowNotice("Couldn't open the client from NEKCA CRM: " + ex.Message);
            }
        });
    }

    private readonly ServiceProvider provider;
    private readonly LocalDataFolder dataFolder;

    /// <summary>Saves any unsaved edits before the window closes (runs off the UI thread to avoid a deadlock).</summary>
    private void SavePending()
    {
        try
        {
            var session = provider.GetRequiredService<IntakeSession>();
            if (session.HasUnsavedChanges)
                Task.Run(session.SaveAsync).Wait(TimeSpan.FromSeconds(5));
        }
        catch (Exception ex)
        {
            StartupLog.Write("Save on close failed", ex);
        }
    }

    private static HostInfo BuildHostInfo(string? experiment)
    {
        var version = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

        string browser;
        try { browser = "WebView2 " + CoreWebView2Environment.GetAvailableBrowserVersionString(); }
        catch (Exception ex) { browser = "WebView2 not found: " + ex.Message; }

        return new HostInfo(
            AppVersion: version,
            HostKind: experiment is null ? "Desktop" : $"Desktop · {experiment}",
            MachineName: Environment.MachineName,
            RunningFrom: AppContext.BaseDirectory,
            Runtime: RuntimeInformation.FrameworkDescription,
            BrowserEngine: browser);
    }

    /// <summary>Folders the "It works" page tests for write access.</summary>
    private static IEnumerable<CheckTarget> CheckTargets(string clientsRoot)
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

        yield return new CheckTarget("Documents", documents);
        yield return new CheckTarget("Client files folder", clientsRoot);

        var oneDrive = Environment.GetEnvironmentVariable("OneDriveCommercial")
                       ?? Environment.GetEnvironmentVariable("OneDrive");
        if (!string.IsNullOrEmpty(oneDrive))
            yield return new CheckTarget("OneDrive (work)", oneDrive);

        yield return new CheckTarget("Crisis Fuel team folder (synced)",
            Path.Combine(profile, "Northeast Kingdom Community Action, Inc", "3025 Crisis Fuel (07 31) - General"));
    }
}
