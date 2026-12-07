using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;

namespace DellLuefter;

/// <summary>
/// Autostart mit erhöhten Rechten über die Windows-Aufgabenplanung.
/// Der Run-Schlüssel (HKCU\...\Run) startet Programme mit requireAdministrator-Manifest nicht,
/// deshalb eine Aufgabe "Bei Anmeldung" mit "Mit höchsten Privilegien ausführen".
/// Die EXE wird dafür nach %ProgramFiles%\DellLuefter kopiert, damit die mit Adminrechten
/// gestartete Datei nicht in einem vom Benutzer beschreibbaren Ordner liegt.
/// </summary>
internal static class Autostart
{
    public const string TaskName = "DellLuefter";
    public static string InstallDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "DellLuefter");
    public static string InstallExe => Path.Combine(InstallDir, "DellLuefter.exe");
    private static string SchTasks => Path.Combine(Environment.SystemDirectory, "schtasks.exe");

    public static bool IsEnabled() => Run(out _, "/Query", "/TN", TaskName) == 0;

    /// <summary>Pfad der EXE, die die Aufgabe startet (null, wenn keine Aufgabe existiert).</summary>
    public static string? RegisteredCommand()
    {
        if (Run(out var xml, "/Query", "/TN", TaskName, "/XML") != 0) return null;
        var m = Regex.Match(xml, "<Command>(.*?)</Command>", RegexOptions.Singleline);
        return m.Success ? SecurityElementUnescape(m.Groups[1].Value).Trim('"') : null;
    }

    public static bool RunningFromInstallDir =>
        string.Equals(Path.GetFullPath(Environment.ProcessPath ?? ""), Path.GetFullPath(InstallExe), StringComparison.OrdinalIgnoreCase);

    public static (bool ok, string message) Enable()
    {
        try
        {
            // 1) Läuft die App unter dem angemeldeten Benutzer? (Bei separatem Admin-Konto wäre der Autostart wirkungslos.)
            var id = WindowsIdentity.GetCurrent();
            var sessionUser = SessionUser();
            if (sessionUser != null && !string.Equals(sessionUser, id.Name, StringComparison.OrdinalIgnoreCase))
                return (false, $"Autostart nicht möglich: Die App läuft als „{id.Name}“, angemeldet ist „{sessionUser}“. " +
                               "Ein Autostart mit Adminrechten funktioniert nur, wenn das angemeldete Konto selbst Administrator ist.");

            // 2) EXE in einen nur für Administratoren beschreibbaren Ordner kopieren
            var src = Environment.ProcessPath ?? throw new InvalidOperationException("Programmpfad unbekannt.");
            Directory.CreateDirectory(InstallDir);
            if (!RunningFromInstallDir) File.Copy(src, InstallExe, overwrite: true);

            // 3) Aufgabe registrieren (XML ebenfalls im geschützten Ordner, nicht im Benutzer-TEMP)
            var xmlPath = Path.Combine(InstallDir, "task.xml");
            File.WriteAllText(xmlPath, BuildXml(id.User!.Value, InstallExe), Encoding.Unicode);
            int rc = Run(out var output, "/Create", "/TN", TaskName, "/XML", xmlPath, "/F");
            try { File.Delete(xmlPath); } catch { }
            if (rc != 0) return (false, $"Aufgabenplanung hat abgelehnt (Code {rc}): {output.Trim()}");

            return (true, $"Autostart aktiv: Aufgabe „{TaskName}“ startet {InstallExe} bei jeder Anmeldung mit Adminrechten im Infobereich.");
        }
        catch (Exception ex) { return (false, "Autostart fehlgeschlagen: " + ex.Message); }
    }

    public static (bool ok, string message) Disable()
    {
        try
        {
            int rc = Run(out var output, "/Delete", "/TN", TaskName, "/F");
            if (rc != 0 && IsEnabled()) return (false, $"Aufgabe konnte nicht gelöscht werden (Code {rc}): {output.Trim()}");

            // installierte Kopie entfernen, sofern sie nicht gerade selbst läuft
            if (!RunningFromInstallDir)
            {
                try { if (File.Exists(InstallExe)) File.Delete(InstallExe); } catch { }
                try { if (Directory.Exists(InstallDir) && !Directory.EnumerateFileSystemEntries(InstallDir).Any()) Directory.Delete(InstallDir); } catch { }
            }
            return (true, "Autostart entfernt.");
        }
        catch (Exception ex) { return (false, "Autostart entfernen fehlgeschlagen: " + ex.Message); }
    }

    private static string BuildXml(string userSid, string exe)
    {
        string e(string s) => SecurityElement.Escape(s) ?? "";
        return $"""
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo>
    <Author>Dell Lüftersteuerung</Author>
    <Description>Startet die Dell Lüftersteuerung bei der Anmeldung im Infobereich (mit höchsten Privilegien).</Description>
  </RegistrationInfo>
  <Triggers>
    <LogonTrigger>
      <Enabled>true</Enabled>
      <UserId>{e(userSid)}</UserId>
      <Delay>PT10S</Delay>
    </LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id="Author">
      <UserId>{e(userSid)}</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>true</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
    <IdleSettings>
      <StopOnIdleEnd>false</StopOnIdleEnd>
      <RestartOnIdle>false</RestartOnIdle>
    </IdleSettings>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>false</Hidden>
    <RunOnlyIfIdle>false</RunOnlyIfIdle>
    <WakeToRun>false</WakeToRun>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>7</Priority>
    <RestartOnFailure>
      <Interval>PT1M</Interval>
      <Count>3</Count>
    </RestartOnFailure>
  </Settings>
  <Actions Context="Author">
    <Exec>
      <Command>"{e(exe)}"</Command>
      <Arguments>--tray</Arguments>
      <WorkingDirectory>{e(Path.GetDirectoryName(exe)!)}</WorkingDirectory>
    </Exec>
  </Actions>
</Task>
""";
    }

    private static string SecurityElementUnescape(string s) =>
        s.Replace("&quot;", "\"").Replace("&apos;", "'").Replace("&lt;", "<").Replace("&gt;", ">").Replace("&amp;", "&");

    private static int Run(out string output, params string[] args)
    {
        var psi = new ProcessStartInfo(SchTasks)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(15000)) { try { p.Kill(); } catch { } output = "Zeitüberschreitung"; return -1; }
        output = stdout.Result + stderr.Result;
        return p.ExitCode;
    }

    // ---------------------------------------------------------------- angemeldeter Benutzer der Sitzung
    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WTSQuerySessionInformation(IntPtr server, int sessionId, int infoClass, out IntPtr buffer, out int bytes);
    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);

    private static string? Query(int session, int cls)
    {
        if (!WTSQuerySessionInformation(IntPtr.Zero, session, cls, out var buf, out _)) return null;
        try { return Marshal.PtrToStringUni(buf); } finally { WTSFreeMemory(buf); }
    }

    /// <summary>DOMÄNE\Benutzer der aktuellen Windows-Sitzung (null, wenn nicht ermittelbar).</summary>
    public static string? SessionUser()
    {
        try
        {
            int sid = Process.GetCurrentProcess().SessionId;
            var user = Query(sid, 5);   // WTSUserName
            var dom = Query(sid, 7);    // WTSDomainName
            if (string.IsNullOrEmpty(user)) return null;
            return string.IsNullOrEmpty(dom) ? user : $"{dom}\\{user}";
        }
        catch { return null; }
    }
}
