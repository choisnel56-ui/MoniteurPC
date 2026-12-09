using System.Diagnostics;
using System.Management;
using System.Text.RegularExpressions;

namespace MoniteurPC;

/// <summary>
/// Mode Boost : donne la priorité au jeu en cours et met les programmes d'arrière-plan en retrait.
/// Tout est réversible : Stop() remet chaque programme et le mode d'alimentation comme avant.
/// </summary>
public sealed class GameBoost
{
    private const string HighPerformanceScheme = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";

    // Programmes d'arrière-plan courants mis en priorité basse pendant le Boost (jamais fermés).
    private static readonly string[] Background =
    {
        "steamwebhelper", "EpicWebHelper", "msedgewebview2", "msedge", "chrome", "librewolf", "firefox",
        "murmure", "GoogleDriveFS", "OneDrive", "SearchHost", "PhoneExperienceHost", "WidgetBoard", "Widgets",
        "ms-teams", "Teams", "Spotify", "claude", "node", "MSPCManager", "Kudu", "LocalSend", "transmission-qt",
    };

    private readonly List<(Process Proc, ProcessPriorityClass Previous)> _changed = new();
    private string? _previousScheme;

    public bool Active { get; private set; }
    public string GameName { get; private set; } = "";
    public int GamePid { get; private set; }

    public enum State { Ok, Already, Failed }

    /// <summary>Une action du Boost et son résultat, affichés tels quels dans le widget.</summary>
    public sealed record Step(State State, string Title, string Detail);

    public sealed record Report(string Game, string Detection, List<Step> Steps);

    /// <summary>Retourne null si aucun jeu n'est détecté.</summary>
    public Report? Start()
    {
        var (game, how) = DetectGame();
        if (game == null) return null;

        GameName = FriendlyName(game);
        GamePid = game.Id;
        var steps = new List<Step>();

        // 1. Le jeu passe en priorité haute (pas « temps réel », qui peut bloquer Windows).
        var before = TryGetPriority(game);
        var gameState = TrySetPriority(game, ProcessPriorityClass.High);
        steps.Add(new Step(gameState, "Priorité du jeu",
            gameState switch
            {
                State.Ok => $"{French(before)} → Haute",
                State.Already => "déjà Haute",
                _ => "refusé (protégé par l'anti-triche)",
            }));

        // 2. Les programmes d'arrière-plan passent en priorité basse (ils restent ouverts).
        var lowered = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var refused = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in Background)
            foreach (var p in Process.GetProcessesByName(name))
            {
                if (p.Id == game.Id) continue;
                if (TrySetPriority(p, ProcessPriorityClass.BelowNormal) == State.Failed) refused.Add(p.ProcessName);
                else lowered.Add(p.ProcessName);
            }
        TrySetPriority(Process.GetCurrentProcess(), ProcessPriorityClass.BelowNormal);
        lowered.Add("Moniteur PC");
        steps.Add(new Step(lowered.Count > 1 ? State.Ok : State.Already,
            $"Arrière-plan en priorité basse ({lowered.Count})", string.Join(", ", lowered)));
        if (refused.Count > 0)
            steps.Add(new Step(State.Failed, $"Non modifiés ({refused.Count})", string.Join(", ", refused)));

        // 3. Mode d'alimentation « Haute performance » (s'il ne l'est pas déjà).
        var current = ActiveScheme();
        if (current == null)
            steps.Add(new Step(State.Failed, "Mode d'alimentation", "illisible"));
        else if (current.Equals(HighPerformanceScheme, StringComparison.OrdinalIgnoreCase))
            steps.Add(new Step(State.Already, "Mode d'alimentation", "déjà Haute performance"));
        else
        {
            _previousScheme = current;
            var ok = Powercfg($"/setactive {HighPerformanceScheme}") == 0;
            steps.Add(new Step(ok ? State.Ok : State.Failed, "Mode d'alimentation",
                ok ? "→ Haute performance" : "changement refusé"));
            if (!ok) _previousScheme = null;
        }

        // 4. Vide seulement le cache de réserve (ne retire rien au jeu).
        try
        {
            var r = MemoryCleaner.PurgeStandby();
            steps.Add(new Step(r.FreedGB >= 0.05 ? State.Ok : State.Already, "Cache mémoire vidé",
                $"+{r.FreedGB:0.0} Go · {r.FreeAfterGB:0.0} Go libres"));
        }
        catch (Exception ex) { steps.Add(new Step(State.Failed, "Cache mémoire", ex.Message)); }

        Active = true;
        return new Report(GameName, how, steps);
    }

    private static ProcessPriorityClass? TryGetPriority(Process p)
    {
        try { return p.PriorityClass; } catch { return null; }
    }

    private static string French(ProcessPriorityClass? c) => c switch
    {
        ProcessPriorityClass.Idle => "Basse",
        ProcessPriorityClass.BelowNormal => "Inférieure à la normale",
        ProcessPriorityClass.Normal => "Normale",
        ProcessPriorityClass.AboveNormal => "Supérieure à la normale",
        ProcessPriorityClass.High => "Haute",
        ProcessPriorityClass.RealTime => "Temps réel",
        _ => "?",
    };

    /// <summary>Annule tout ce que Start() a changé et dit ce qui a été remis en place.</summary>
    public string Stop()
    {
        int restored = 0, gone = 0;
        foreach (var (proc, previous) in _changed)
        {
            try
            {
                if (proc.HasExited) gone++;
                else { proc.PriorityClass = previous; restored++; }
            }
            catch { gone++; }
            proc.Dispose();
        }
        _changed.Clear();

        var plan = "";
        if (_previousScheme != null)
        {
            plan = Powercfg($"/setactive {_previousScheme}") == 0 ? " · alimentation rétablie" : " · alimentation NON rétablie";
            _previousScheme = null;
        }
        Active = false;
        GameName = "";
        GamePid = 0;
        return $"{restored} priorité(s) remise(s) comme avant" + (gone > 0 ? $" ({gone} programme(s) fermé(s) entre-temps)" : "") + plan;
    }

    /// <summary>Le jeu s'est-il fermé pendant le Boost ?</summary>
    public bool GameExited()
    {
        if (GamePid == 0) return false;
        try { return Process.GetProcessById(GamePid).HasExited; } catch { return true; }
    }

    // ---------- Détection du jeu ----------

    private static (Process? Game, string How) DetectGame()
    {
        // a) Le programme qui utilise le plus le moteur 3D de la carte graphique.
        foreach (var (pid, pct) in GpuUsageByPid().Where(kv => kv.Value >= 5).OrderByDescending(kv => kv.Value))
        {
            var p = TryGet(pid);
            if (p != null && !IsSystemOrSelf(p))
                return (p, $"détecté : {pct:0} % de la carte graphique");
        }

        // b) Sinon : le plus gros programme installé dans un dossier de jeux (Steam, Epic, etc.).
        var byFolder = Process.GetProcesses()
            .Where(p => !IsSystemOrSelf(p) && IsInGameFolder(p))
            .OrderByDescending(p => { try { return p.WorkingSet64; } catch { return 0; } })
            .FirstOrDefault();
        return (byFolder, "détecté dans le dossier des jeux");
    }

    internal static Dictionary<int, double> GpuUsageByPid()
    {
        var usage = new Dictionary<int, double>();
        try
        {
            using var s = new ManagementObjectSearcher(
                "SELECT Name, UtilizationPercentage FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine");
            foreach (ManagementObject o in s.Get())
            {
                var name = o["Name"] as string ?? "";
                if (!name.EndsWith("engtype_3D", StringComparison.OrdinalIgnoreCase)) continue;
                var m = Regex.Match(name, @"pid_(\d+)_");
                if (!m.Success) continue;
                int pid = int.Parse(m.Groups[1].Value);
                usage[pid] = usage.GetValueOrDefault(pid) + Convert.ToDouble(o["UtilizationPercentage"] ?? 0);
            }
        }
        catch { }
        return usage;
    }

    private static readonly string[] SystemNames =
        { "dwm", "explorer", "csrss", "System", "Idle", "svchost", "MoniteurPC", "nvcontainer", "NVDisplay.Container" };

    internal static bool IsSystemOrSelf(Process p) =>
        p.Id == Environment.ProcessId || p.SessionId == 0 ||
        SystemNames.Contains(p.ProcessName, StringComparer.OrdinalIgnoreCase) ||
        Background.Contains(p.ProcessName, StringComparer.OrdinalIgnoreCase);

    internal static bool IsInGameFolder(Process p)
    {
        try
        {
            var path = p.MainModule?.FileName ?? "";
            return path.Contains(@"\steamapps\common\", StringComparison.OrdinalIgnoreCase) ||
                   path.Contains(@"\Epic Games\", StringComparison.OrdinalIgnoreCase) ||
                   path.Contains(@"\XboxGames\", StringComparison.OrdinalIgnoreCase) ||
                   path.Contains(@"\GOG Games\", StringComparison.OrdinalIgnoreCase) ||
                   path.Contains(@"\Riot Games\", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    internal static string FriendlyName(Process p)
    {
        if (p.ProcessName.StartsWith("GZWClient", StringComparison.OrdinalIgnoreCase)) return "Gray Zone Warfare";
        try
        {
            var product = p.MainModule?.FileVersionInfo.ProductName;
            if (!string.IsNullOrWhiteSpace(product)) return product.Trim();
        }
        catch { }
        if (!string.IsNullOrWhiteSpace(p.MainWindowTitle)) return p.MainWindowTitle.Trim();
        return Regex.Replace(p.ProcessName, @"-Win64-Shipping$", "");
    }

    // ---------- Outils ----------

    private State TrySetPriority(Process p, ProcessPriorityClass target)
    {
        try
        {
            var previous = p.PriorityClass;
            if (previous == target) return State.Already;
            p.PriorityClass = target;
            _changed.Add((p, previous));
            return State.Ok;
        }
        catch { return State.Failed; }   // processus protégé (anti-triche, système…)
    }

    private static Process? TryGet(int pid)
    {
        try { return Process.GetProcessById(pid); } catch { return null; }
    }

    private static string? ActiveScheme()
    {
        var output = RunPowercfg("/getactivescheme");
        var m = Regex.Match(output, @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
        return m.Success ? m.Value : null;
    }

    private static int Powercfg(string args)
    {
        RunPowercfg(args, out int code);
        return code;
    }

    private static string RunPowercfg(string args) => RunPowercfg(args, out _);

    private static string RunPowercfg(string args, out int exitCode)
    {
        exitCode = -1;
        try
        {
            using var p = Process.Start(new ProcessStartInfo("powercfg.exe", args)
            {
                CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true,
            })!;
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(5000);
            exitCode = p.ExitCode;
            return output;
        }
        catch { return ""; }
    }
}
