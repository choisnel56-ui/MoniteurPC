using System.Runtime.InteropServices;

namespace MoniteurPC;

/// <summary>
/// Puissance de la carte NVIDIA lue directement dans le pilote (nvml.dll).
/// Sur certains pilotes, la lecture « instantanée » est refusée mais les échantillons
/// de puissance restent disponibles : on fait alors la moyenne des échantillons récents.
/// </summary>
public sealed class NvmlPower
{
    private const int TotalPowerSamples = 0;   // NVML_TOTAL_POWER_SAMPLES
    private readonly IntPtr _device;
    private ulong _lastSeen;
    private float? _last;

    public bool Available { get; }

    public NvmlPower()
    {
        try
        {
            Available = nvmlInit_v2() == 0 && nvmlDeviceGetHandleByIndex_v2(0, out _device) == 0;
        }
        catch { Available = false; }   // pas de carte NVIDIA / pas de nvml.dll
    }

    /// <summary>Puissance moyenne depuis le dernier appel, en watts.</summary>
    public float? ReadWatts()
    {
        if (!Available) return null;
        try
        {
            if (nvmlDeviceGetPowerUsage(_device, out uint mw) == 0) return _last = mw / 1000f;

            uint count = 0;
            if (nvmlDeviceGetSamples(_device, TotalPowerSamples, _lastSeen, out _, ref count, null) != 0 || count == 0)
                return _last;
            var samples = new Sample[count];
            if (nvmlDeviceGetSamples(_device, TotalPowerSamples, _lastSeen, out _, ref count, samples) != 0 || count == 0)
                return _last;

            double sum = 0;
            for (int i = 0; i < count; i++)
            {
                sum += (uint)samples[i].Value;   // milliwatts
                _lastSeen = Math.Max(_lastSeen, samples[i].TimeStamp);
            }
            return _last = (float)(sum / count / 1000);
        }
        catch { return null; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Sample { public ulong TimeStamp; public ulong Value; }

    [DllImport("nvml.dll")] private static extern int nvmlInit_v2();
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);
    [DllImport("nvml.dll")]
    private static extern int nvmlDeviceGetSamples(IntPtr device, int type, ulong lastSeenTimeStamp,
        out int sampleValType, ref uint sampleCount, [Out] Sample[]? samples);
}
