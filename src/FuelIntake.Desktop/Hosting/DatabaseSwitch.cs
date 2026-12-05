using System.Diagnostics;
using System.IO;
using System.Windows;
using FuelIntake.Core.Storage;
using FuelIntake.SqlStore;

namespace FuelIntake.Desktop.Hosting;

/// <summary>
/// Settings → Database → DEV / PROD. Writes <c>{ "use": "DEV" }</c> or <c>{ "use": "PROD" }</c> to this computer's
/// sql-experiment.json (a hand-written file is kept as sql-experiment.before-switch.json first) and restarts the app.
/// </summary>
internal sealed class DatabaseSwitch(string settingsPath, DatabaseKind current) : IDatabaseSwitch
{
    public const string RestartArg = "--restarted-from";

    public DatabaseChoice Current { get; } = current == DatabaseKind.Prod ? DatabaseChoice.Prod : DatabaseChoice.Dev;

    public async Task SwitchAsync(DatabaseChoice to)
    {
        if (to == Current) return;
        await Task.Run(() => SqlExperimentSettings.WriteSwitch(settingsPath, to == DatabaseChoice.Prod ? DatabaseKind.Prod : DatabaseKind.Dev));
        StartupLog.Write($"Switching to the {to.ToString().ToUpperInvariant()} database; restarting");
        await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            // closing the window saves unsaved changes first (MainWindow.Closing)
            Application.Current.MainWindow?.Close();
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"{RestartArg} {Environment.ProcessId}") { UseShellExecute = false });
            Application.Current.Shutdown(0);
        });
    }

    /// <summary>After a switch, the new app waits for the old one to finish closing (it may still be saving).</summary>
    public static void WaitForPrevious(IReadOnlyList<string> args)
    {
        for (var i = 0; i + 1 < args.Count; i++)
        {
            if (args[i] != RestartArg || !int.TryParse(args[i + 1], out var pid)) continue;
            try
            {
                using var old = Process.GetProcessById(pid);
                old.WaitForExit(TimeSpan.FromSeconds(20));
            }
            catch (ArgumentException) { /* already gone */ }
            catch (Exception ex) { StartupLog.Write("Couldn't wait for the previous window to close", ex); }
        }
    }
}
