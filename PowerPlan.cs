using System.Diagnostics;
using System.Text.RegularExpressions;

namespace DellLuefter;

/// <summary>
/// Verwaltet den Energieplan "Leise+" – eine Kopie des ursprünglichen Plans, in der die maximale
/// CPU-Leistung und der Turbo begrenzt werden. Weniger Abwärme = niedrigere Lüfterdrehzahl im BIOS-Profil.
/// </summary>
public static class PowerPlan
{
    public static readonly Guid QuietPlusGuid = new("6f1c2b7e-4d3a-4c1e-9b8a-0d5e1f2a3b4c");
    public static readonly Guid BalancedGuid = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    private static readonly Regex GuidRx = new(@"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");

    private static (int Code, string Output) Run(string args)
    {
        var psi = new ProcessStartInfo("powercfg.exe", args)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        using var p = Process.Start(psi)!;
        string o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit(10000);
        return (p.ExitCode, o);
    }

    public static Guid? GetActive()
    {
        var (_, o) = Run("/getactivescheme");
        var m = GuidRx.Match(o);
        return m.Success ? Guid.Parse(m.Value) : null;
    }

    public static bool Exists(Guid g) => Run("/list").Output.Contains(g.ToString(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Legt Leise+ als Kopie des Quellplans an (falls noch nicht vorhanden).</summary>
    public static string? EnsureQuietPlus(Guid source)
    {
        if (Exists(QuietPlusGuid)) return null;
        var (c, o) = Run($"/duplicatescheme {source} {QuietPlusGuid}");
        if (c != 0) return "Energieplan konnte nicht kopiert werden: " + o.Trim();
        Run($"/changename {QuietPlusGuid} \"Leise+ (Dell Lüftersteuerung)\" \"Kopie mit begrenzter CPU-Leistung für leisere Lüfter\"");
        return null;
    }

    /// <summary>Setzt CPU-Limit/Turbo im Leise+-Plan (Netz und Akku) und aktiviert ihn.</summary>
    public static string? ApplyLimits(int maxCpuPercent, bool turbo)
    {
        maxCpuPercent = Math.Clamp(maxCpuPercent, 20, 100);
        int boost = turbo ? 2 : 0; // 0 = deaktiviert, 2 = aggressiv
        var cmds = new[]
        {
            $"/setacvalueindex {QuietPlusGuid} SUB_PROCESSOR PROCTHROTTLEMAX {maxCpuPercent}",
            $"/setdcvalueindex {QuietPlusGuid} SUB_PROCESSOR PROCTHROTTLEMAX {maxCpuPercent}",
            $"/setacvalueindex {QuietPlusGuid} SUB_PROCESSOR PERFBOOSTMODE {boost}",
            $"/setdcvalueindex {QuietPlusGuid} SUB_PROCESSOR PERFBOOSTMODE {boost}",
            $"/setactive {QuietPlusGuid}"
        };
        foreach (var a in cmds)
        {
            var (c, o) = Run(a);
            if (c != 0) return $"powercfg {a} -> {o.Trim()}";
        }
        return null;
    }

    public static string? Activate(Guid g)
    {
        var (c, o) = Run($"/setactive {g}");
        return c == 0 ? null : "Energieplan konnte nicht aktiviert werden: " + o.Trim();
    }

    public static string? Delete()
    {
        if (!Exists(QuietPlusGuid)) return null;
        if (GetActive() == QuietPlusGuid) return "Leise+ ist aktiv und kann nicht gelöscht werden.";
        var (c, o) = Run($"/delete {QuietPlusGuid}");
        return c == 0 ? null : o.Trim();
    }
}
