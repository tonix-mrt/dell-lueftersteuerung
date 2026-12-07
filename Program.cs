namespace DellLuefter;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        using var mutex = new Mutex(true, "DellLuefter_SingleInstance", out bool isNew);
        if (!isNew)
        {
            MessageBox.Show("Die Dell Lüftersteuerung läuft bereits (siehe Infobereich der Taskleiste).",
                "Dell Lüftersteuerung", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}
