using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using FuelIntake.Core.Documents;

namespace FuelIntake.Desktop.Hosting;

/// <summary>
/// Clients' files folders in Documents\Fuel Intake Files (<see cref="FileSystemClientFilesFolders"/>), shown in File
/// Explorer, with the Fuel Intake Files folder pinned to Quick Access once per person.
/// </summary>
public static class LocalClientFilesFolders
{
    public static IClientFilesFolders Create(Dispatcher dispatcher, string appDataFolder) => new FileSystemClientFilesFolders(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), ClientFilesFolder.RootName),
        dir => Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { dir }, UseShellExecute = false }),
        root => PinOnceAsync(dispatcher, appDataFolder, root),
        (message, ex) => StartupLog.Write(message, ex));

    /// <summary>
    /// Pins the folder to File Explorer's Quick Access once per person, so it's in the left-hand list of every Open /
    /// Attach window. No admin rights needed; if it fails the folder still works.
    /// </summary>
    private static async Task PinOnceAsync(Dispatcher dispatcher, string appDataFolder, string root)
    {
        var flag = Path.Combine(appDataFolder, "quick-access-pinned.txt");
        if (File.Exists(flag)) return;
        await dispatcher.InvokeAsync(() =>
        {
            try
            {
                var type = Type.GetTypeFromProgID("Shell.Application") ?? throw new InvalidOperationException("no Windows shell");
                dynamic shell = Activator.CreateInstance(type)!;
                var folder = shell.NameSpace(root);
                folder?.Self.InvokeVerb("pintohome");
                StartupLog.Write("Pinned the Fuel Intake Files folder to Quick Access.");
            }
            catch (Exception ex) { StartupLog.Write("Couldn't pin the Fuel Intake Files folder to Quick Access.", ex); }
        });
        try
        {
            Directory.CreateDirectory(appDataFolder);
            File.WriteAllText(flag, DateTime.Now.ToString("O"));
        }
        catch (IOException) { /* try again next time */ }
    }
}
