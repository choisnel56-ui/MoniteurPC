using System.IO;
using System.Text;
using LibreHardwareMonitor.Hardware;

namespace MoniteurPC;

public sealed record FanReading(string Name, float Rpm);

public sealed class Snapshot
{
    public string CpuName = "Processeur";
    public float? CpuTemp, CpuPower, CpuLoad, CpuClockMHz;

    public string GpuName = "Carte graphique";
    public float? GpuTemp, GpuHotSpot, GpuPower, GpuLoad, GpuClockMHz, GpuFanRpm, GpuFanPct, VramUsedMB, VramTotalMB;

    public bool GpuFanControllable;

    public float? RamUsedGB, RamAvailGB;

    public List<FanReading> Fans = new();
}

/// <summary>Lit les capteurs matériels via LibreHardwareMonitorLib.</summary>
public sealed class SensorReader : IDisposable
{
    private readonly Computer _computer;
    private readonly object _lock = new();
    private ISensor? _gpuFanControl;
    private readonly NvmlPower _nvml = new();

    /// <summary>Force la vitesse du ventilateur de la carte graphique (en %).</summary>
    public bool SetGpuFan(float percent)
    {
        lock (_lock)
        {
            if (_gpuFanControl?.Control is not { } c) return false;
            c.SetSoftware(Math.Clamp(percent, c.MinSoftwareValue, c.MaxSoftwareValue));
            return true;
        }
    }

    /// <summary>Rend la main au pilote (courbe automatique d'origine).</summary>
    public void SetGpuFanAuto()
    {
        lock (_lock) { _gpuFanControl?.Control?.SetDefault(); }
    }

    public SensorReader()
    {
        _computer = new Computer
        {
            IsCpuEnabled = true,
            IsGpuEnabled = true,
            IsMemoryEnabled = true,
            IsMotherboardEnabled = true,
        };
        _computer.Open();
    }

    public Snapshot Read()
    {
        lock (_lock) return ReadUnlocked();
    }

    private Snapshot ReadUnlocked()
    {
        _computer.Accept(new UpdateVisitor());
        var snap = new Snapshot();

        foreach (var hw in _computer.Hardware)
        {
            switch (hw.HardwareType)
            {
                case HardwareType.Cpu:
                    snap.CpuName = ShortCpuName(hw.Name);
                    snap.CpuTemp = Find(hw, SensorType.Temperature, "CPU Package", "Core Max", "Core Average");
                    snap.CpuPower = Find(hw, SensorType.Power, "CPU Package", "Package");
                    snap.CpuLoad = Find(hw, SensorType.Load, "CPU Total");
                    snap.CpuClockMHz = All(hw)
                        .Where(s => s.SensorType == SensorType.Clock && s.Value > 0 &&
                                    !s.Name.Contains("Bus", StringComparison.OrdinalIgnoreCase))
                        .Select(s => s.Value)
                        .DefaultIfEmpty(null)
                        .Max();
                    break;

                case HardwareType.GpuNvidia:
                case HardwareType.GpuAmd:
                case HardwareType.GpuIntel:
                    // Privilégie la carte dédiée si une carte intégrée est aussi présente.
                    if (snap.GpuTemp != null && hw.HardwareType == HardwareType.GpuIntel) break;
                    snap.GpuName = hw.Name.Replace("NVIDIA ", "").Replace("GeForce ", "");
                    snap.GpuTemp = Find(hw, SensorType.Temperature, "GPU Core");
                    snap.GpuHotSpot = Find(hw, SensorType.Temperature, "GPU Hot Spot");
                    snap.GpuPower = Find(hw, SensorType.Power, "GPU Package", "GPU Power", "GPU Board Power");
                    snap.GpuLoad = Find(hw, SensorType.Load, "GPU Core");
                    snap.GpuClockMHz = Find(hw, SensorType.Clock, "GPU Core");
                    snap.GpuFanRpm = All(hw).FirstOrDefault(s => s.SensorType == SensorType.Fan && s.Value.HasValue)?.Value;
                    var fanCtl = All(hw).FirstOrDefault(s => s.SensorType == SensorType.Control && s.Value.HasValue);
                    snap.GpuFanPct = fanCtl?.Value;
                    _gpuFanControl ??= fanCtl?.Control != null ? fanCtl : null;
                    snap.GpuFanControllable = _gpuFanControl != null;
                    snap.VramUsedMB = Find(hw, SensorType.SmallData, "GPU Memory Used", "D3D Dedicated Memory Used");
                    snap.VramTotalMB = Find(hw, SensorType.SmallData, "GPU Memory Total");
                    break;

                case HardwareType.Memory:
                    if (hw.Name.Contains("Virtual", StringComparison.OrdinalIgnoreCase)) break;
                    snap.RamUsedGB ??= Find(hw, SensorType.Data, "Memory Used");
                    snap.RamAvailGB ??= Find(hw, SensorType.Data, "Memory Available");
                    break;

                case HardwareType.Motherboard:
                    foreach (var s in All(hw).Where(s => s.SensorType == SensorType.Fan && s.Value > 100))
                        snap.Fans.Add(new FanReading(FrenchFanName(s.Name), s.Value!.Value));
                    break;
            }
        }
        // Pilote NVIDIA qui ne publie pas la puissance via les capteurs : on la lit dans nvml.dll.
        snap.GpuPower ??= _nvml.ReadWatts();
        return snap;
    }

    /// <summary>Liste brute de tous les capteurs (diagnostic : MoniteurPC.exe --dump).</summary>
    public string Dump()
    {
        _computer.Accept(new UpdateVisitor());
        var sb = new StringBuilder();
        foreach (var hw in _computer.Hardware)
        {
            sb.AppendLine($"[{hw.HardwareType}] {hw.Name}");
            foreach (var sub in hw.SubHardware)
                sb.AppendLine($"  sous-composant: [{sub.HardwareType}] {sub.Name}");
            foreach (var s in All(hw))
                sb.AppendLine($"    {s.SensorType,-12} {s.Name,-32} {s.Value}");
        }
        return sb.ToString();
    }

    private static IEnumerable<ISensor> All(IHardware hw) =>
        hw.Sensors.Concat(hw.SubHardware.SelectMany(All));

    private static float? Find(IHardware hw, SensorType type, params string[] names)
    {
        var candidates = All(hw).Where(s => s.SensorType == type && s.Value.HasValue).ToList();
        foreach (var n in names)
        {
            var match = candidates.FirstOrDefault(s => s.Name.Equals(n, StringComparison.OrdinalIgnoreCase));
            if (match != null) return match.Value;
        }
        return null;
    }

    private static string ShortCpuName(string name) =>
        name.Replace("13th Gen ", "").Replace("12th Gen ", "").Replace("14th Gen ", "")
            .Replace("Intel Core ", "").Replace("Intel(R) Core(TM) ", "").Replace("AMD ", "").Trim();

    private static string FrenchFanName(string name) =>
        name.Replace("Fan", "Ventilateur").Replace("CPU", "processeur").Replace("System", "boîtier");

    public void Dispose()
    {
        // Toujours rendre le ventilateur au pilote en quittant.
        try { SetGpuFanAuto(); } catch { }
        _computer.Close();
    }

    private sealed class UpdateVisitor : IVisitor
    {
        public void VisitComputer(IComputer computer) => computer.Traverse(this);
        public void VisitHardware(IHardware hardware)
        {
            hardware.Update();
            foreach (var sub in hardware.SubHardware) sub.Accept(this);
        }
        public void VisitSensor(ISensor sensor) { }
        public void VisitParameter(IParameter parameter) { }
    }
}

public static class Dumper
{
    public static void Run(string path)
    {
        using var r = new SensorReader();
        r.Read();               // premier passage : certains capteurs ne répondent qu'au 2e
        Thread.Sleep(1200);
        File.WriteAllText(path, r.Dump(), Encoding.UTF8);
    }
}
