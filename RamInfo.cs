using System.Management;
using System.Text.RegularExpressions;

namespace MoniteurPC;

/// <summary>Caractéristiques fixes des barrettes de mémoire (lues une fois au démarrage, via WMI).</summary>
public sealed class RamInfo
{
    public string Type = "";            // DDR4, DDR5…
    public int Modules;                 // nombre de barrettes
    public double ModuleGB;             // taille d'une barrette
    public string Brand = "";
    public int ConfiguredMTs;           // vitesse réelle actuelle
    public int RatedMTs;                // vitesse prévue par le fabricant (d'après la référence)
    public int? CasLatency;             // CL (d'après la référence)
    public double? Voltage;             // en volts

    public static RamInfo Read()
    {
        var info = new RamInfo();
        using var searcher = new ManagementObjectSearcher(
            "SELECT Capacity, Manufacturer, PartNumber, Speed, ConfiguredClockSpeed, SMBIOSMemoryType, ConfiguredVoltage FROM Win32_PhysicalMemory");
        foreach (ManagementObject m in searcher.Get())
        {
            info.Modules++;
            info.ModuleGB = Convert.ToUInt64(m["Capacity"] ?? 0UL) / 1073741824.0;
            info.Brand = (m["Manufacturer"] as string)?.Trim() ?? "";
            info.ConfiguredMTs = Math.Max(info.ConfiguredMTs, Convert.ToInt32(m["ConfiguredClockSpeed"] ?? 0));
            info.RatedMTs = Math.Max(info.RatedMTs, Convert.ToInt32(m["Speed"] ?? 0));
            info.Type = Convert.ToInt32(m["SMBIOSMemoryType"] ?? 0) switch
            {
                24 => "DDR3", 26 => "DDR4", 34 => "DDR5", _ => "DDR",
            };
            if (m["ConfiguredVoltage"] is uint mv && mv > 0) info.Voltage = mv / 1000.0;

            // Les références de type « …3600C18 » donnent la vitesse et la latence prévues (profil XMP).
            var part = (m["PartNumber"] as string)?.Trim() ?? "";
            var match = Regex.Match(part, @"(\d{4})C(\d{2})");
            if (match.Success)
            {
                info.RatedMTs = Math.Max(info.RatedMTs, int.Parse(match.Groups[1].Value));
                info.CasLatency = int.Parse(match.Groups[2].Value);
            }
        }
        return info;
    }
}
