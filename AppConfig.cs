using System.Text.Json;

namespace DellLuefter;

/// <summary>Einstellungen, gespeichert unter %APPDATA%\DellLuefter\config.json</summary>
public sealed class AppConfig
{
    public bool AutoEnabled { get; set; }
    public string ProfileBattery { get; set; } = Profiles.QuietPlus;
    public string ProfileAcNormal { get; set; } = "Quiet";
    public string ProfileHigh { get; set; } = "Optimized";
    public int TempHigh { get; set; } = 85;
    public int TempHysteresis { get; set; } = 10;
    public int LoadHigh { get; set; } = 75;
    public int LoadWindowSec { get; set; } = 30;
    public int MinIntervalMin { get; set; } = 3;
    public bool HeatRuleOnBattery { get; set; }

    // Leise+ : BIOS "Quiet" + Kopie des Energieplans mit begrenzter CPU-Leistung
    public int QuietPlusMaxCpu { get; set; } = 70;
    public bool QuietPlusTurbo { get; set; }

    // Manuelle Steuerung
    public string ManualBiosProfile { get; set; } = "Quiet";
    public int ManualMaxCpu { get; set; } = 80;
    public bool ManualTurbo { get; set; }

    public bool RestorePlanOnExit { get; set; } = true;
    public bool MinimizeToTray { get; set; } = true;
    public bool CloseToTray { get; set; } = true;      // Schließen-Kreuz -> weiter im Infobereich
    public bool TrayHintShown { get; set; }
    public string? OriginalPlanGuid { get; set; }

    public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DellLuefter");
    private static string FilePath => Path.Combine(Dir, "config.json");

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(FilePath)) ?? new AppConfig();
        }
        catch { /* defekte Datei -> Standardwerte */ }
        return new AppConfig();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}

public static class Profiles
{
    public const string QuietPlus = "QuietPlus";
    public const string Standard = "Standard";
    public const string Manual = "Manual";

    public static string Display(string key) => key switch
    {
        "Optimized" => "Optimiert",
        "Cool" => "Kühl",
        "Quiet" => "Leise",
        "UltraPerformance" => "Ultra-Performance",
        QuietPlus => "Leise+",
        Standard => "Standard (nur Windows)",
        Manual => "Manuell",
        _ => key
    };
}
