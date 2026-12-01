using System.IO;
using System.Security.Cryptography;
using System.Text;
using FuelIntake.Core.Model;
using FuelIntake.Core.Storage;

namespace FuelIntake.Desktop.Hosting;

/// <summary>
/// The local backup copy of database clients' records: after every save, the latest record of that client is written to
/// %LOCALAPPDATA%\FuelIntake\backup on this computer, encrypted for this Windows user (DPAPI), so a copied file can't be
/// read anywhere else. File names are case ids, never client names. Only this computer's own saves are copied.
/// </summary>
internal static class LocalBackup
{
    private static readonly byte[] Purpose = Encoding.UTF8.GetBytes("FuelIntake local backup v1");

    public static string Folder => Path.Combine(StartupLog.AppDataFolder, "backup");

    public static void Write(string clientId, IntakeRecord record)
    {
        Directory.CreateDirectory(Folder);
        var file = Path.Combine(Folder, SqlStore.DatabaseClientStore.CaseIdOf(clientId).ToString("N") + ".intake.protected");
        var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(IntakeJson.Serialize(record)), Purpose, DataProtectionScope.CurrentUser);
        var temp = file + ".saving";
        File.WriteAllBytes(temp, bytes);
        File.Move(temp, file, overwrite: true);
    }

    /// <summary>A backed-up record (only on the computer and Windows account that wrote it).</summary>
    public static IntakeRecord Read(string file) =>
        IntakeJson.Deserialize(Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(file), Purpose, DataProtectionScope.CurrentUser)));
}
