using System.Diagnostics;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;

namespace MoniteurPC;

/// <summary>Mesures d'images par seconde d'un programme.</summary>
public sealed record FpsStats(double Fps, double Avg, double Low1, double FrameTimeMs, int Frames, string Source);

/// <summary>
/// Compte les images affichées par chaque programme, comme PresentMon : on écoute les
/// événements « Present » que Windows publie (ETW). Rien n'est injecté dans le jeu,
/// donc aucun risque avec les anti-triche. Exige les droits administrateur.
/// </summary>
public sealed class FrameCounter : IDisposable
{
    private const string SessionName = "MoniteurPC-FPS";
    private static readonly Guid Dxgi = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");    // DirectX 10/11/12
    private static readonly Guid D3D9 = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");    // DirectX 9
    private static readonly Guid DxgKrnl = new("802EC45A-1E99-4B83-9920-87C98277BA9D"); // tout le reste (Vulkan, OpenGL)
    private const int DxgiPresentStart = 42, D3D9PresentStart = 1, KernelPresent = 184;
    private const ulong KernelPresentKeyword = 0x8000000;

    private const double WindowMs = 30_000;   // historique conservé par programme (pour le « 1 % bas »)

    private readonly TraceEventSession _session;
    private readonly Thread _thread;
    private readonly object _lock = new();
    private readonly Dictionary<int, Frames> _byPid = new();

    /// <summary>Pour le diagnostic : événements reçus par (fournisseur, numéro).</summary>
    public Dictionary<string, int>? Trace { get; set; }

    private sealed class Frames
    {
        public readonly Queue<double> Api = new();     // Present côté DirectX
        public readonly Queue<double> Kernel = new();  // Present côté noyau graphique
    }

    public FrameCounter()
    {
        _session = new TraceEventSession(SessionName) { StopOnDispose = true };
        _session.EnableProvider(Dxgi, TraceEventLevel.Informational);
        _session.EnableProvider(D3D9, TraceEventLevel.Informational);
        _session.EnableProvider(DxgKrnl, TraceEventLevel.Informational, KernelPresentKeyword);
        _session.Source.AllEvents += OnEvent;
        _thread = new Thread(() => { try { _session.Source.Process(); } catch { } })
        { IsBackground = true, Name = "FPS ETW" };
        _thread.Start();
    }

    private void OnEvent(TraceEvent e)
    {
        if (Trace is { } t)
            lock (t) { var k = $"{e.ProviderName} #{(int)e.ID} {e.EventName}"; t[k] = t.GetValueOrDefault(k) + 1; }

        bool api = (e.ProviderGuid == Dxgi && (int)e.ID == DxgiPresentStart) ||
                   (e.ProviderGuid == D3D9 && (int)e.ID == D3D9PresentStart);
        bool kernel = e.ProviderGuid == DxgKrnl && (int)e.ID == KernelPresent;
        if (!api && !kernel) return;

        var now = e.TimeStamp.Ticks / 10_000.0;   // horodatage du pilote, en ms
        lock (_lock)
        {
            if (!_byPid.TryGetValue(e.ProcessID, out var f)) _byPid[e.ProcessID] = f = new Frames();
            var q = api ? f.Api : f.Kernel;
            q.Enqueue(now);
            while (q.Count > 0 && now - q.Peek() > WindowMs) q.Dequeue();
        }
    }

    // Windows livre les événements par paquets (jusqu'à ~1 s de retard) : on tolère ce délai.
    private const double Latency = 1500;
    private static double Now => DateTime.Now.Ticks / 10_000.0;

    /// <summary>Image par image pour un programme (null s'il n'affiche rien).</summary>
    public FpsStats? Get(int pid)
    {
        double[] times;
        string source;
        lock (_lock)
        {
            if (!_byPid.TryGetValue(pid, out var f)) return null;
            // Si DirectX parle, on l'utilise ; sinon (Vulkan, OpenGL) on prend le noyau. Jamais les deux.
            var q = f.Api.Count > 1 && Now - f.Api.Last() < 2000 + Latency ? f.Api : f.Kernel;
            times = q.ToArray();
            source = q == f.Api ? "DirectX" : "Vulkan / OpenGL";
        }
        if (times.Length < 2) return null;

        if (Now - times[^1] > 2000 + Latency) return null;   // plus rien depuis 2 s : le programme est en pause / réduit

        // FPS « en direct » : images de la dernière seconde reçue.
        var newest = times[^1];
        int lastSecond = times.Count(t => newest - t < 1000);
        var gaps = new double[times.Length - 1];
        for (int i = 1; i < times.Length; i++) gaps[i - 1] = times[i] - times[i - 1];

        var span = times[^1] - times[0];
        double avg = span > 0 ? gaps.Length * 1000 / span : 0;

        // « 1 % bas » : moyenne des 1 % d'images les plus lentes, exprimée en FPS.
        var slow = gaps.OrderByDescending(g => g).Take(Math.Max(1, gaps.Length / 100)).Average();
        double low1 = slow > 0 ? 1000 / slow : 0;

        var recent = gaps.Skip(Math.Max(0, gaps.Length - lastSecond)).DefaultIfEmpty(0).Average();
        return new FpsStats(lastSecond, avg, low1, recent, times.Length, source);
    }

    /// <summary>Programmes qui affichent des images en ce moment, du plus rapide au plus lent.</summary>
    public List<(int Pid, int Fps)> Active()
    {
        var now = Now;
        lock (_lock)
        {
            foreach (var pid in _byPid.Where(kv => Stale(kv.Value, now)).Select(kv => kv.Key).ToList())
                _byPid.Remove(pid);
            return _byPid
                .Where(kv => Math.Max(Last(kv.Value.Api), Last(kv.Value.Kernel)) > now - 2000 - Latency)
                .Select(kv => (kv.Key, Math.Max(LastSecond(kv.Value.Api), LastSecond(kv.Value.Kernel))))
                .Where(x => x.Item2 > 0)
                .OrderByDescending(x => x.Item2)
                .ToList();
        }
    }

    private static double Last(Queue<double> q) => q.Count == 0 ? 0 : q.Last();
    private static int LastSecond(Queue<double> q) { var n = Last(q); return q.Count(t => n - t < 1000); }

    private static bool Stale(Frames f, double now) =>
        (f.Api.Count == 0 || now - f.Api.Last() > WindowMs) && (f.Kernel.Count == 0 || now - f.Kernel.Last() > WindowMs);

    public void Dispose()
    {
        try { _session.Dispose(); } catch { }
    }

    /// <summary>Test : MoniteurPC.exe --fpstest fichier → écoute 8 s et liste les programmes et leurs FPS.</summary>
    public static string SelfTest()
    {
        var sb = new System.Text.StringBuilder();
        using var fc = new FrameCounter { Trace = new() };
        Thread.Sleep(8000);
        sb.AppendLine("Événements reçus :");
        lock (fc.Trace) foreach (var (k, v) in fc.Trace.OrderByDescending(kv => kv.Value)) sb.AppendLine($"  {v,7}  {k}");
        sb.AppendLine("Programmes qui affichent des images :");
        foreach (var (pid, fps) in fc.Active())
        {
            string name; try { name = Process.GetProcessById(pid).ProcessName; } catch { name = "?"; }
            var s = fc.Get(pid);
            sb.AppendLine($"  {name} ({pid}) : {fps} FPS · moy {s?.Avg:0.0} · 1 % bas {s?.Low1:0.0} · {s?.FrameTimeMs:0.0} ms");
        }
        return sb.ToString();
    }
}
