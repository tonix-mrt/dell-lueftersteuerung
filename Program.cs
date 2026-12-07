namespace DellLuefter;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        bool startInTray = args.Any(a => a.Equals("--tray", StringComparison.OrdinalIgnoreCase) || a.Equals("/tray", StringComparison.OrdinalIgnoreCase));

        using var mutex = new Mutex(true, "DellLuefter_SingleInstance", out bool isNew);
        using var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "DellLuefter_Show");
        if (!isNew)
        {
            // Läuft bereits (z. B. per Autostart im Infobereich) -> vorhandenes Fenster nach vorne holen
            if (!startInTray) showEvent.Set();
            return;
        }

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => CrashLog(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => CrashLog(e.ExceptionObject as Exception);

        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm(startInTray, showEvent));
    }

    private static void CrashLog(Exception? ex)
    {
        try
        {
            Directory.CreateDirectory(AppConfig.Dir);
            File.AppendAllText(Path.Combine(AppConfig.Dir, "DellLuefter.log"),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  Unbehandelter Fehler: {ex}{Environment.NewLine}");
        }
        catch { }
    }
}
