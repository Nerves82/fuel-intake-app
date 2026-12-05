using System.IO;
using System.IO.Pipes;
using System.Text;
using FuelIntake.Core.Storage;
using Microsoft.Win32;

namespace FuelIntake.Desktop.Hosting;

/// <summary>
/// "Start fuel application" from NEKCA CRM opens a nekca-fuel-intake:// link (<see cref="OpenClientLink"/>). Windows runs
/// Fuel Intake with the link; when Fuel Intake is already open, the new copy hands the link to it over a pipe that only
/// this Windows user can reach, and closes. The link is registered for this Windows user only (no admin rights).
/// </summary>
internal static class OpenClientRequests
{
    private static string PipeName => $"NekcaFuelIntake-{Environment.UserDomainName}-{Environment.UserName}".Replace('\\', '-');
    private static Mutex? running;

    /// <summary>True when this is the first Fuel Intake open for this user; the others hand their link to it.</summary>
    public static bool IsFirst()
    {
        running = new Mutex(initiallyOwned: true, $@"Local\{PipeName}", out var createdNew);
        return createdNew;
    }

    /// <summary>Sends the client id to the Fuel Intake already open. False when it couldn't be reached.</summary>
    public static bool HandOver(Guid clientId)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(3000);
            var bytes = Encoding.UTF8.GetBytes(clientId.ToString("D"));
            pipe.Write(bytes, 0, bytes.Length);
            return true;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            StartupLog.Write("Couldn't hand the client over to the Fuel Intake already open", ex);
            return false;
        }
    }

    /// <summary>Listens for links handed over by later copies, for as long as the app runs.</summary>
    public static void Listen(Action<Guid> open)
    {
        _ = Task.Run(async () =>
        {
            while (true)
            {
                try
                {
                    await using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await pipe.WaitForConnectionAsync();
                    using var reader = new StreamReader(pipe, Encoding.UTF8);
                    if (Guid.TryParse((await reader.ReadToEndAsync()).Trim(), out var id)) open(id);
                }
                catch (Exception ex)
                {
                    StartupLog.Write("Link from NEKCA CRM not received", ex);
                    await Task.Delay(1000);
                }
            }
        });
    }

    /// <summary>Points nekca-fuel-intake:// links at this copy of the app (HKEY_CURRENT_USER: this Windows user only).</summary>
    public static void Register()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (exe is null) return;
            using var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{OpenClientLink.Scheme}");
            key.SetValue("", "URL:NEKCA Fuel Intake");
            key.SetValue("URL Protocol", "");
            using var command = key.CreateSubKey(@"shell\open\command");
            var want = $"\"{exe}\" \"%1\"";
            if (!string.Equals(command.GetValue("") as string, want, StringComparison.OrdinalIgnoreCase)) command.SetValue("", want);
        }
        catch (Exception ex)
        {
            StartupLog.Write("Couldn't register nekca-fuel-intake:// links", ex);
        }
    }
}
