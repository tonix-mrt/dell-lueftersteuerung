using System.Management;
using System.Runtime.InteropServices;
using System.Text;

namespace DellLuefter;

public sealed class SensorSnapshot
{
    public double? CpuTemp { get; set; }
    public string TempSource { get; set; } = "–";
    public List<(string Name, int Celsius)> Temps { get; } = new();
    public List<(string Name, int Rpm)> Fans { get; } = new();
    public double? BatteryTemp { get; set; }
    public int? CpuLoad { get; set; }
    public bool OnAc { get; set; }
}

/// <summary>
/// Zugriff auf "Dell Data Vault" (DDV) – im BIOS eingebaute ACPI-WMI-Schnittstelle
/// (GUID 8A42EA14-4F2A-FD45-6422-0087F7A7E608, Klasse DDVWmiMethodFunction in root\wmi).
/// Zwei Wege:
///   CIM  – normaler WMI-Methodenaufruf (Windows übersetzt das Ergebnis anhand des MOF-Schemas)
///   RAW  – WmiExecuteMethodW aus advapi32: liefert die unveränderten Bytes des BIOS
/// </summary>
public sealed class DdvClient : IDisposable
{
    public static readonly Guid DdvGuid = new("8A42EA14-4F2A-FD45-6422-0087F7A7E608");

    // Methoden-IDs laut MOF
    public const uint IdBatteryTemperature = 7;
    public const uint IdVersion = 18;
    public const uint IdFanSensors = 32;
    public const uint IdThermalSensors = 34;

    private ManagementObject? _obj;
    private IntPtr _raw = IntPtr.Zero;
    public string? InstanceName { get; private set; }
    public string InitInfo { get; private set; } = "";
    public bool Present => _obj != null || _raw != IntPtr.Zero;

    [DllImport("advapi32.dll")] private static extern uint WmiOpenBlock(ref Guid guid, uint desiredAccess, out IntPtr handle);
    [DllImport("advapi32.dll")] private static extern uint WmiCloseBlock(IntPtr handle);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern uint WmiExecuteMethodW(IntPtr handle, string instanceName, uint methodId,
        uint inSize, byte[] inBuffer, ref uint outSize, [Out] byte[]? outBuffer);
    private const uint WMIGUID_QUERY = 0x0001, WMIGUID_EXECUTE = 0x0010;

    public void Initialize()
    {
        var sb = new StringBuilder();
        try
        {
            using var s = new ManagementObjectSearcher(@"root\wmi", "SELECT * FROM DDVWmiMethodFunction");
            foreach (ManagementObject o in s.Get()) { _obj = o; break; }
            InstanceName = _obj?["InstanceName"] as string;
            sb.Append(_obj == null ? "DDV-CIM: keine Instanz. " : $"DDV-CIM: Instanz '{InstanceName}'. ");
        }
        catch (Exception ex) { sb.Append("DDV-CIM nicht verfügbar: ").Append(ex.Message).Append(". "); }

        try
        {
            var g = DdvGuid;
            uint rc = WmiOpenBlock(ref g, WMIGUID_QUERY | WMIGUID_EXECUTE, out _raw);
            if (rc != 0) { _raw = IntPtr.Zero; sb.Append($"DDV-RAW: WmiOpenBlock Fehler {rc}."); }
            else sb.Append("DDV-RAW: geöffnet.");
        }
        catch (Exception ex) { _raw = IntPtr.Zero; sb.Append("DDV-RAW nicht verfügbar: ").Append(ex.Message); }
        InitInfo = sb.ToString();
    }

    // ---------------------------------------------------------------- CIM-Weg
    public sealed class CimResult
    {
        public byte[]? Buffer; public long? Integer; public string? Error; public string Shape = "";
    }

    public CimResult CallCim(string method, uint arg)
    {
        var r = new CimResult();
        if (_obj == null) { r.Error = "keine CIM-Instanz"; return r; }
        try
        {
            var inp = _obj.GetMethodParameters(method);
            string? argName = null;
            foreach (PropertyData p in inp.Properties) { argName = p.Name; break; }
            if (argName != null) inp[argName] = arg;
            var outp = _obj.InvokeMethod(method, inp, null);
            if (outp == null) { r.Error = "kein Rückgabeobjekt"; return r; }
            r.Shape = Describe(outp, 0);
            foreach (PropertyData p in outp.Properties)
            {
                if (p.Name == "ReturnValue") continue;
                ExtractValue(p.Value, r);
            }
        }
        catch (Exception ex) { r.Error = ex.GetType().Name + ": " + ex.Message; }
        return r;
    }

    private static void ExtractValue(object? v, CimResult r)
    {
        switch (v)
        {
            case null: return;
            case byte[] b: r.Buffer = b; return;
            case ManagementBaseObject mbo:
                long? len = null;
                foreach (PropertyData p in mbo.Properties)
                {
                    if (p.Value is byte[] bb) r.Buffer = bb;
                    else if (p.Value is uint or int or ulong or long or ushort) len = Convert.ToInt64(p.Value);
                }
                if (r.Buffer != null && len is > 0 && len < r.Buffer.Length) r.Buffer = r.Buffer[..(int)len.Value];
                return;
            case uint or int or ulong or long or ushort or byte:
                r.Integer = Convert.ToInt64(v); return;
        }
    }

    private static string Describe(ManagementBaseObject o, int depth)
    {
        var sb = new StringBuilder();
        foreach (PropertyData p in o.Properties)
        {
            sb.Append(new string(' ', depth * 2 + 6)).Append(p.Name).Append(" : ").Append(p.Type).Append(p.IsArray ? "[]" : "");
            if (p.Value is ManagementBaseObject child) sb.AppendLine().Append(Describe(child, depth + 1));
            else if (p.Value is byte[] b) sb.Append(" = ").AppendLine(BitConverter.ToString(b));
            else sb.Append(" = ").AppendLine(p.Value?.ToString() ?? "null");
        }
        return sb.ToString();
    }

    public string MethodSignatures()
    {
        if (_obj == null) return "      (keine CIM-Instanz)\r\n";
        var sb = new StringBuilder();
        try
        {
            using var cls = new ManagementClass(@"root\wmi", "DDVWmiMethodFunction", null);
            foreach (MethodData m in cls.Methods)
            {
                if (!m.Name.Contains("Sensor") && m.Name != "ReturnVersion" && m.Name != "BatteryTemperature") continue;
                sb.Append("      ").Append(m.Name).Append("(");
                if (m.InParameters != null) foreach (PropertyData p in m.InParameters.Properties) sb.Append($"in {p.Type} {p.Name} ");
                if (m.OutParameters != null) foreach (PropertyData p in m.OutParameters.Properties) sb.Append($"out {p.Type} {p.Name} ");
                sb.AppendLine(")");
            }
        }
        catch (Exception ex) { sb.Append("      Fehler: ").AppendLine(ex.Message); }
        return sb.ToString();
    }

    // ---------------------------------------------------------------- RAW-Weg
    public byte[]? CallRaw(uint methodId, uint arg, out string? error)
    {
        error = null;
        if (_raw == IntPtr.Zero) { error = "kein RAW-Handle"; return null; }
        var names = new List<string>();
        if (!string.IsNullOrEmpty(InstanceName)) names.Add(InstanceName!);
        names.Add(@"ACPI\PNP0C14\DDV_0");
        names.Add(@"ACPI\PNP0C14\0_0");
        var input = BitConverter.GetBytes(arg);
        foreach (var name in names.Distinct())
        {
            try
            {
                uint size = 4096;
                var buf = new byte[size];
                uint rc = WmiExecuteMethodW(_raw, name, methodId, (uint)input.Length, input, ref size, buf);
                if (rc == 122) { buf = new byte[size]; rc = WmiExecuteMethodW(_raw, name, methodId, (uint)input.Length, input, ref size, buf); }
                if (rc == 0) return buf[..(int)Math.Min(size, (uint)buf.Length)];
                error = $"WmiExecuteMethodW('{name}') Fehler {rc}";
            }
            catch (Exception ex) { error = ex.Message; }
        }
        return null;
    }

    public void Dispose()
    {
        if (_raw != IntPtr.Zero) { WmiCloseBlock(_raw); _raw = IntPtr.Zero; }
        _obj?.Dispose();
    }
}

/// <summary>
/// Sensoren ohne Treiber: DDV (Dell-BIOS) für CPU-/Systemtemperaturen, Lüfterdrehzahl und Akku-Temperatur,
/// ACPI-Thermalzonen als Fallback.
/// </summary>
public sealed class Sensors : IDisposable
{
    private readonly DdvClient _ddv = new();
    private enum Mode { Unknown, Cim, Raw, None }
    private Mode _thermalMode = Mode.Unknown, _fanMode = Mode.Unknown, _batMode = Mode.Unknown;
    private uint _batArg = 1;
    public string DdvInfo { get; private set; } = "";

    public void Initialize()
    {
        _ddv.Initialize();
        var t = Probe(DdvClient.IdThermalSensors, "ThermalSensorInformation", 0, ParseThermal, ref _thermalMode);
        var f = Probe(DdvClient.IdFanSensors, "FanSensorInformation", 0, ParseFans, ref _fanMode);
        ProbeBattery();
        DdvInfo = $"{_ddv.InitInfo}  Thermal: {_thermalMode}{(t > 0 ? $" ({t} Sensoren)" : "")}, Lüfter: {_fanMode}{(f > 0 ? $" ({f})" : "")}, Akku-Temp: {_batMode}";
    }

    private int Probe<T>(uint id, string name, uint arg, Func<byte[], List<T>> parse, ref Mode mode)
    {
        var c = _ddv.CallCim(name, arg);
        if (c.Buffer != null && parse(c.Buffer).Count > 0) { mode = Mode.Cim; return parse(c.Buffer).Count; }
        var raw = _ddv.CallRaw(id, arg, out _);
        if (raw != null && parse(raw).Count > 0) { mode = Mode.Raw; return parse(raw).Count; }
        mode = Mode.None;
        return 0;
    }

    private void ProbeBattery()
    {
        foreach (uint arg in new uint[] { 1, 0 })
        {
            var c = _ddv.CallCim("BatteryTemperature", arg);
            if (c.Integer is > 2000 and < 3800) { _batMode = Mode.Cim; _batArg = arg; return; }
            var raw = _ddv.CallRaw(DdvClient.IdBatteryTemperature, arg, out _);
            if (raw is { Length: >= 4 } && BitConverter.ToUInt32(raw, 0) is > 2000 and < 3800) { _batMode = Mode.Raw; _batArg = arg; return; }
        }
        _batMode = Mode.None;
    }

    private byte[]? Get(Mode mode, uint id, string name, uint arg) => mode switch
    {
        Mode.Cim => _ddv.CallCim(name, arg).Buffer,
        Mode.Raw => _ddv.CallRaw(id, arg, out _),
        _ => null
    };

    // ---------------------------------------------------------------- Parser
    // Linux-Treiber dell-wmi-ddv: Thermal-Eintrag 5 Byte (Typ, aktuell, min, max, ?), Lüfter-Eintrag 3 Byte (Typ, RPM LE16),
    // am Ende ein Abschlussbyte. Falls das BIOS einen 4-Byte-Längenkopf voranstellt, wird er erkannt und entfernt.
    private static byte[] StripHeader(byte[] b)
    {
        if (b.Length >= 5)
        {
            uint len = BitConverter.ToUInt32(b, 0);
            if (len > 0 && len <= b.Length - 4) return b[4..(4 + (int)len)];
        }
        return b;
    }

    private static string ThermalName(byte type) => type switch
    {
        0x00 => "CPU",
        0x11 => "Grafik",
        0x22 => "Speicher",
        0x33 => "Sonstige",
        0x44 => "Umgebung",
        0xFF => "Unbekannt",
        _ => $"0x{type:X2}"
    };

    /// <summary>
    /// Anzahl vollständiger Einträge. DDV hängt ein 0xFF-Abschlussbyte an (Länge = n·Größe + 1);
    /// dann zählt die Länge, nicht das erste 0xFF – Typ 0xFF kommt auch als echter Sensor vor
    /// (PB16250, BIOS 2.19: 7 Einträge, der letzte mit Typ 0xFF).
    /// </summary>
    private static int EntryCount(byte[] b, int size, out bool byLength)
    {
        byLength = b.Length % size == 1 && b[^1] == 0xFF;
        return b.Length / size;
    }

    public static List<(string Name, int Celsius)> ParseThermal(byte[] raw)
    {
        var res = new List<(string, int)>();
        foreach (var b in new[] { StripHeader(raw), raw })
        {
            res.Clear();
            int n = EntryCount(b, 5, out bool byLength);
            for (int k = 0; k < n; k++)
            {
                int i = k * 5;
                if (!byLength && b[i] == 0xFF) break;
                int now = (sbyte)b[i + 1];
                if (now <= 0 || now > 120) continue;
                res.Add((ThermalName(b[i]), now));
            }
            if (res.Count > 0) break;
        }
        // gleichnamige Sensoren durchnummerieren (CPU bleibt eindeutig "CPU")
        var dup = res.GroupBy(x => x.Item1).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        var cnt = new Dictionary<string, int>();
        for (int j = 0; j < res.Count; j++)
        {
            var name = res[j].Item1;
            if (name == "CPU" || !dup.Contains(name)) continue;
            cnt[name] = cnt.GetValueOrDefault(name) + 1;
            res[j] = ($"{name} {cnt[name]}", res[j].Item2);
        }
        return res;
    }

    public static List<(string Name, int Rpm)> ParseFans(byte[] raw)
    {
        var res = new List<(string, int)>();
        foreach (var b in new[] { StripHeader(raw), raw })
        {
            res.Clear();
            int idx = 0;
            int n = EntryCount(b, 3, out bool byLength);
            for (int k = 0; k < n; k++)
            {
                int i = k * 3;
                if (!byLength && b[i] == 0xFF) break;
                int rpm = b[i + 1] | (b[i + 2] << 8);
                if (rpm > 15000) { res.Clear(); break; }
                res.Add(($"Lüfter {++idx}" + (b[i] == 0 ? " (CPU)" : ""), rpm));
            }
            if (res.Count > 0) break;
        }
        return res;
    }

    // ---------------------------------------------------------------- Lesen
    public SensorSnapshot Read()
    {
        var snap = new SensorSnapshot
        {
            OnAc = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online,
            CpuLoad = ReadCpuLoad()
        };

        var t = Get(_thermalMode, DdvClient.IdThermalSensors, "ThermalSensorInformation", 0);
        if (t != null) snap.Temps.AddRange(ParseThermal(t));
        var f = Get(_fanMode, DdvClient.IdFanSensors, "FanSensorInformation", 0);
        if (f != null) snap.Fans.AddRange(ParseFans(f));

        if (_batMode == Mode.Cim)
        {
            var c = _ddv.CallCim("BatteryTemperature", _batArg);
            if (c.Integer is > 2000 and < 3800) snap.BatteryTemp = Math.Round((c.Integer.Value - 2731) / 10.0, 1);
        }
        else if (_batMode == Mode.Raw)
        {
            var raw = _ddv.CallRaw(DdvClient.IdBatteryTemperature, _batArg, out _);
            if (raw is { Length: >= 4 }) { uint v = BitConverter.ToUInt32(raw, 0); if (v is > 2000 and < 3800) snap.BatteryTemp = Math.Round((v - 2731) / 10.0, 1); }
        }

        if (snap.Temps.Count > 0)
        {
            var cpu = snap.Temps.FirstOrDefault(x => x.Name == "CPU");
            if (cpu.Name != null) { snap.CpuTemp = cpu.Celsius; snap.TempSource = $"Dell-BIOS-Sensor CPU ({_thermalMode})"; }
            else { snap.CpuTemp = snap.Temps.Max(x => x.Celsius); snap.TempSource = $"Dell-BIOS-Sensor, Maximum ({_thermalMode})"; }
        }
        else
        {
            var acpi = ReadAcpiMax();
            if (acpi != null) { snap.CpuTemp = acpi; snap.TempSource = "ACPI-Thermalzone"; }
            else snap.TempSource = snap.BatteryTemp != null ? "nur Akku-Temperatur verfügbar (nicht für Automatik)" : "keine Temperaturquelle";
        }
        return snap;
    }

    private static int? ReadCpuLoad()
    {
        try
        {
            using var s = new ManagementObjectSearcher(@"root\cimv2",
                "SELECT PercentProcessorTime FROM Win32_PerfFormattedData_PerfOS_Processor WHERE Name='_Total'");
            foreach (ManagementBaseObject o in s.Get())
                return Convert.ToInt32(o["PercentProcessorTime"]);
        }
        catch { }
        return null;
    }

    private static double? ReadAcpiMax() => ReadAcpiMax(out _);
    private static double? ReadAcpiMax(out string detail)
    {
        var sb = new StringBuilder();
        double? max = null;
        try
        {
            using var s = new ManagementObjectSearcher(@"root\cimv2", "SELECT * FROM Win32_PerfFormattedData_Counters_ThermalZoneInformation");
            int n = 0;
            foreach (ManagementBaseObject o in s.Get())
            {
                n++;
                var hp = Convert.ToDouble(o["HighPrecisionTemperature"] ?? 0);
                double c = hp > 0 ? hp / 10.0 - 273.15 : Convert.ToDouble(o["Temperature"] ?? 0) - 273.15;
                sb.Append($"{o["Name"]}={c:0.0}°C ");
                if (c > 0 && c < 125) max = max == null ? c : Math.Max(max.Value, c);
            }
            sb.Insert(0, $"PerfCounter-Zonen: {n} ");
        }
        catch (Exception ex) { sb.Append("PerfCounter: ").Append(ex.Message).Append(' '); }
        try
        {
            using var s = new ManagementObjectSearcher(@"root\wmi", "SELECT * FROM MSAcpi_ThermalZoneTemperature");
            int n = 0;
            foreach (ManagementBaseObject o in s.Get())
            {
                n++;
                double c = Convert.ToDouble(o["CurrentTemperature"]) / 10.0 - 273.15;
                sb.Append($"{o["InstanceName"]}={c:0.0}°C ");
                if (c > 0 && c < 125) max = max == null ? c : Math.Max(max.Value, c);
            }
            sb.Append($"| MSAcpi-Zonen: {n}");
        }
        catch (Exception ex) { sb.Append("| MSAcpi: ").Append(ex.Message); }
        detail = sb.ToString();
        return max == null ? null : Math.Round(max.Value, 1);
    }

    // ---------------------------------------------------------------- Diagnose
    public string Diagnose()
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== Dell Lüftersteuerung – Sensor-Diagnose v2 ===");
        sb.AppendLine($"Zeit: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"Modell: {Query(@"root\cimv2", "Win32_ComputerSystem", "Model")}, BIOS: {Query(@"root\cimv2", "Win32_BIOS", "SMBIOSBIOSVersion")}");
        sb.AppendLine(DdvInfo);
        sb.AppendLine("Signaturen:");
        sb.Append(_ddv.MethodSignatures());

        void Cim(string name, uint arg)
        {
            var r = _ddv.CallCim(name, arg);
            sb.AppendLine($"  CIM {name}({arg}): " + (r.Error ?? "OK"));
            if (r.Shape.Length > 0) sb.Append(r.Shape);
        }
        void Raw(string name, uint id, uint arg)
        {
            var b = _ddv.CallRaw(id, arg, out var err);
            sb.AppendLine($"  RAW {name}#{id}({arg}): " + (b == null ? err : $"{b.Length} Byte: {BitConverter.ToString(b)}"));
        }

        sb.AppendLine("Version:");
        Cim("ReturnVersion", 0); Raw("ReturnVersion", DdvClient.IdVersion, 0);
        sb.AppendLine("Thermal:");
        foreach (uint a in new uint[] { 0, 1 }) { Cim("ThermalSensorInformation", a); Raw("ThermalSensorInformation", DdvClient.IdThermalSensors, a); }
        sb.AppendLine("Lüfter:");
        foreach (uint a in new uint[] { 0, 1 }) { Cim("FanSensorInformation", a); Raw("FanSensorInformation", DdvClient.IdFanSensors, a); }
        sb.AppendLine("Akku-Temperatur:");
        foreach (uint a in new uint[] { 0, 1, 2 }) { Cim("BatteryTemperature", a); Raw("BatteryTemperature", DdvClient.IdBatteryTemperature, a); }

        ReadAcpiMax(out var acpi);
        sb.AppendLine("ACPI: " + acpi);
        var snap = Read();
        sb.AppendLine($"Ergebnis: CPU={snap.CpuTemp?.ToString() ?? "-"} ({snap.TempSource}), Sensoren={string.Join(", ", snap.Temps.Select(x => $"{x.Name}={x.Celsius}"))}, " +
                      $"Lüfter={string.Join(", ", snap.Fans.Select(x => $"{x.Name}={x.Rpm}"))}, Akku={snap.BatteryTemp?.ToString() ?? "-"}");
        return sb.ToString();
    }

    private static string Query(string ns, string cls, string prop)
    {
        try
        {
            using var s = new ManagementObjectSearcher(ns, $"SELECT {prop} FROM {cls}");
            foreach (ManagementBaseObject o in s.Get()) return o[prop]?.ToString() ?? "-";
        }
        catch { }
        return "-";
    }

    public void Dispose() => _ddv.Dispose();
}
