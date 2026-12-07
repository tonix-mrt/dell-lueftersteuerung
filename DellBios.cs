using System.Management;
using System.Text;

namespace DellLuefter;

/// <summary>
/// Zugriff auf die im BIOS integrierte Dell-WMI-Schnittstelle (root\dcim\sysman\biosattributes).
/// Keine Dell-Software erforderlich.
/// </summary>
public sealed class DellBios
{
    private const string Ns = @"root\dcim\sysman\biosattributes";
    private ManagementScope? _scope;

    public bool Available { get; private set; }
    public string? AttributeName { get; private set; }
    public string[] PossibleValues { get; private set; } = Array.Empty<string>();
    public bool PasswordSet { get; private set; }
    public string? Error { get; private set; }

    public static string StatusText(int code) => code switch
    {
        0 => "Erfolgreich",
        1 => "Fehlgeschlagen",
        2 => "Ungültiger Parameter",
        3 => "Zugriff verweigert (BIOS-Admin-Passwort?)",
        4 => "Nicht unterstützt",
        5 => "Speicherfehler",
        6 => "Protokollfehler",
        _ => $"Code {code}"
    };

    public bool Initialize()
    {
        try
        {
            _scope = new ManagementScope(Ns);
            _scope.Connect();

            ManagementBaseObject? found = null;
            using (var s = new ManagementObjectSearcher(_scope, new ObjectQuery("SELECT * FROM EnumerationAttribute")))
            {
                foreach (ManagementBaseObject o in s.Get())
                {
                    var name = o["AttributeName"] as string;
                    if (name == "ThermalManagement") { found = o; break; }
                    if (found == null && name != null && name.Contains("Thermal", StringComparison.OrdinalIgnoreCase))
                        found = o;
                }
            }
            if (found == null)
            {
                Error = "Kein Thermal-Attribut im BIOS gefunden.";
                return false;
            }
            AttributeName = (string)found["AttributeName"];
            PossibleValues = ((found["PossibleValue"] as string[]) ?? Array.Empty<string>())
                .Where(v => !string.IsNullOrWhiteSpace(v)).ToArray();

            try
            {
                using var ps = new ManagementObjectSearcher(_scope, new ObjectQuery("SELECT * FROM PasswordObject WHERE NameId='Admin'"));
                foreach (ManagementBaseObject p in ps.Get())
                    PasswordSet = Convert.ToInt32(p["IsPasswordSet"]) == 1;
            }
            catch { PasswordSet = false; }

            Available = true;
            return true;
        }
        catch (Exception ex)
        {
            Error = $"Dell-BIOS-WMI nicht erreichbar: {ex.Message}";
            return false;
        }
    }

    public string? ReadCurrent()
    {
        if (!Available || _scope == null) return null;
        try
        {
            using var s = new ManagementObjectSearcher(_scope,
                new ObjectQuery($"SELECT * FROM EnumerationAttribute WHERE AttributeName='{AttributeName}'"));
            foreach (ManagementBaseObject o in s.Get())
                return o["CurrentValue"] as string;
        }
        catch { }
        return null;
    }

    /// <summary>Setzt das Thermalprofil. Rückgabe: Dell-Statuscode (0 = OK).</summary>
    public int Set(string value, string? password)
    {
        if (!Available || _scope == null || AttributeName == null) return 4;
        using var cls = new ManagementClass(_scope, new ManagementPath("BIOSAttributeInterface"), null);
        foreach (ManagementObject inst in cls.GetInstances())
        {
            using (inst)
            {
                var inParams = inst.GetMethodParameters("SetAttribute");
                if (string.IsNullOrEmpty(password))
                {
                    inParams["SecType"] = 0u;
                    inParams["SecHndCount"] = 0u;
                    inParams["SecHandle"] = new byte[] { 0 };
                }
                else
                {
                    var bytes = Encoding.UTF8.GetBytes(password);
                    inParams["SecType"] = 1u;
                    inParams["SecHndCount"] = (uint)bytes.Length;
                    inParams["SecHandle"] = bytes;
                }
                inParams["AttributeName"] = AttributeName;
                inParams["AttributeValue"] = value;
                var outParams = inst.InvokeMethod("SetAttribute", inParams, null);
                return Convert.ToInt32(outParams["Status"]);
            }
        }
        return 4;
    }
}
