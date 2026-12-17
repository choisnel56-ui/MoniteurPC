using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace MoniteurPC;

public partial class MainWindow : Window
{
    private const string TaskName = "MoniteurPC";
    private static readonly string SettingsPath = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MoniteurPC", "settings.json");

    // Palette Ardoise : rouge candy = normal, ambre = chaud, blanc = trop chaud.
    private static readonly Color Cyan = Color.FromRgb(0xE3, 0x24, 0x2B);
    private static readonly Color Yellow = Color.FromRgb(0xFF, 0xB3, 0x47);
    private static readonly Color Magenta = Color.FromRgb(0xFF, 0xFF, 0xFF);
    private static readonly Brush Green = Freeze(new SolidColorBrush(Cyan));
    private static readonly Brush Amber = Freeze(new SolidColorBrush(Yellow));
    private static readonly Brush Red = Freeze(new SolidColorBrush(Magenta));
    private static readonly Brush TextBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xF3, 0xED, 0xED)));

    private static readonly Dictionary<Brush, System.Windows.Media.Effects.DropShadowEffect> Glows = new()
    {
        [Green] = Glow(Cyan), [Amber] = Glow(Yellow), [Red] = Glow(Magenta),
    };

    private static System.Windows.Media.Effects.DropShadowEffect Glow(Color c)
    {
        var e = new System.Windows.Media.Effects.DropShadowEffect { Color = c, BlurRadius = 14, ShadowDepth = 0, Opacity = 0.85 };
        e.Freeze();
        return e;
    }

    private SensorReader? _reader;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _busy;
    private Settings _settings = new();

    // Ventilateur de la carte graphique
    private const float FanSafetyTemp = 83f;      // au-delà, retour automatique au mode Auto
    private bool _fanManual;
    private float? _lastGpuFanPct;
    private readonly DispatcherTimer _fanApply = new() { Interval = TimeSpan.FromMilliseconds(250) };

    public MainWindow()
    {
        InitializeComponent();
        LoadSettings();
        _fanApply.Tick += (_, _) => { _fanApply.Stop(); ApplyFan(); };
        BoostBtn.Background = BoostOff;
        BoostBtn.BorderBrush = BoostBorder;
        Loaded += async (_, _) =>
        {
            try { ShowRamInfo(await Task.Run(RamInfo.Read)); } catch { /* infos facultatives */ }
            try { _reader = await Task.Run(() => new SensorReader()); }
            catch (Exception ex) { ShowStatus("Capteurs indisponibles : " + ex.Message); return; }
            _timer.Tick += async (_, _) => await Refresh();
            _timer.Start();
            await Refresh();
            StartGameOverlay();
        };
        Closing += (_, _) =>
        {
            SaveSettings();
            _timer.Stop();
            _fpsTimer.Stop();
            _overlay?.Close();
            _frames?.Dispose();
            if (_boost.Active) _boost.Stop();   // on ne laisse jamais le PC « boosté » après fermeture
            _reader?.Dispose();
        };
        StateChanged += (_, _) => { if (WindowState == WindowState.Normal) ShowInTaskbar = false; };
    }

    // ---------- Mise à jour des mesures ----------

    private async Task Refresh()
    {
        if (_busy || _reader == null) return;
        _busy = true;
        try
        {
            var s = await Task.Run(_reader.Read);
            _lastSnapshot = s;
            Render(s);
            CheckBoostGame();
            LiveDot.Fill = Green;
        }
        catch (Exception ex)
        {
            LiveDot.Fill = Red;
            ShowStatus("Erreur de lecture : " + ex.Message);
        }
        finally { _busy = false; }
    }

    private void Render(Snapshot s)
    {
        CpuName.Text = s.CpuName;
        SetTemp(CpuTemp, CpuBar, s.CpuTemp, warn: 75, hot: 90);
        CpuPower.Text = Watts(s.CpuPower);
        CpuLoad.Text = Pct(s.CpuLoad);
        CpuClock.Text = s.CpuClockMHz is float c ? $"{c / 1000:0.00} GHz" : "—";

        GpuName.Text = s.GpuName;
        SetTemp(GpuTemp, GpuBar, s.GpuTemp, warn: 72, hot: 85);
        GpuPower.Text = s.GpuPower is null ? "non fournie" : Watts(s.GpuPower);
        GpuPower.ToolTip = s.GpuPower is null ? "Le pilote NVIDIA actuel ne transmet pas la puissance de la carte." : null;
        GpuLoad.Text = Pct(s.GpuLoad);
        GpuHot.Text = s.GpuHotSpot is float h ? $"{h:0} °C" : "—";
        GpuClock.Text = s.GpuClockMHz is float g ? $"{g:0} MHz" : "—";
        GpuVram.Text = s.VramUsedMB is float u
            ? (s.VramTotalMB is float t ? $"{u / 1024:0.0} / {t / 1024:0} Go" : $"{u / 1024:0.0} Go")
            : "—";
        GpuFan.Text = s.GpuFanRpm is float rpm
            ? (s.GpuFanPct is float p ? $"{rpm:0} tr/min · {p:0} %" : $"{rpm:0} tr/min")
            : (s.GpuFanPct is float p2 ? $"{p2:0} %" : "—");

        _lastGpuFanPct = s.GpuFanPct;
        FanControlPanel.Visibility = s.GpuFanControllable ? Visibility.Visible : Visibility.Collapsed;
        if (_fanManual && s.GpuTemp >= FanSafetyTemp)
            SetFanAuto($"Sécurité : carte à {s.GpuTemp:0} °C, retour en Auto");

        if (s.RamUsedGB is float used && s.RamAvailGB is float avail)
        {
            var total = used + avail;
            RamText.Text = $"{used:0.0} / {total:0} Go";
            RamFree.Text = $"{avail:0.0} Go";
            SetBar(RamBar, used / total);
        }

        FansList.ItemsSource = s.Fans;
        FansPanel.Visibility = s.Fans.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        (TotalLabel.Text, TotalPower.Text) = (s.CpuPower, s.GpuPower) switch
        {
            (float a, float b) => ("Consommation CPU + GPU", $"{a + b:0} W"),
            (float a, null) => ("Consommation processeur", $"{a:0} W"),
            (null, float b) => ("Consommation carte graphique", $"{b:0} W"),
            _ => ("Consommation", "—"),
        };

        if (s.CpuTemp == null && s.CpuPower == null)
            ShowStatus("Température et puissance du processeur indisponibles : vérifie que le pilote PawnIO est installé.");
        else
            Status.Visibility = Visibility.Collapsed;
    }

    private void ShowRamInfo(RamInfo r)
    {
        if (r.Modules == 0) return;

        RamSpeed.Text = $"{r.Type} · {r.ConfiguredMTs} MT/s";
        if (r.RatedMTs > r.ConfiguredMTs + 50)
        {
            RamSpeedWarn.Visibility = Visibility.Visible;
            RamSpeed.ToolTip = RamSpeedWarn.ToolTip =
                $"Tes barrettes sont prévues pour {r.RatedMTs} MT/s mais tournent à {r.ConfiguredMTs} MT/s.\n" +
                "Le profil XMP du BIOS peut être réglé plus haut, mais avec 4 barrettes la carte mère " +
                "limite souvent la vitesse pour rester stable.";
            RamSpeed.Text = $"{r.Type} · {r.ConfiguredMTs} / {r.RatedMTs} MT/s";
        }

        RamModules.Text = $"{r.Modules} × {r.ModuleGB:0} Go {r.Brand}".Trim();
        var parts = new List<string>();
        if (r.CasLatency is int cl) parts.Add($"CL{cl}");
        if (r.Voltage is double v) parts.Add($"{v:0.00} V");
        RamTiming.Text = parts.Count > 0 ? string.Join(" · ", parts) : "—";
        RamTiming.ToolTip = r.CasLatency != null
            ? $"Latence CL{r.CasLatency} prévue par le fabricant à {r.RatedMTs} MT/s." : null;
    }

    private static void SetTemp(TextBlock text, Rectangle bar, float? value, float warn, float hot)
    {
        if (value is not float v) { text.Text = "—"; text.Foreground = TextBrush; SetBar(bar, 0); return; }
        var brush = v >= hot ? Red : v >= warn ? Amber : Green;
        text.Text = $"{v:0}°";
        text.Foreground = brush;
        text.Effect = Glows[brush];
        bar.Fill = brush;
        bar.Effect = Glows[brush];
        SetBar(bar, v / 100f);
    }

    private static void SetBar(Rectangle bar, float ratio)
    {
        if (bar.RenderTransform is ScaleTransform st)
            st.ScaleX = Math.Clamp(ratio, 0, 1);
    }

    private static string Watts(float? w) => w is float v ? $"{v:0.0} W" : "—";
    private static string Pct(float? p) => p is float v ? $"{v:0} %" : "—";

    private void ShowStatus(string msg)
    {
        Status.Text = msg;
        Status.Visibility = Visibility.Visible;
    }

    // ---------- Interactions ----------

    // ---------- Largeur réglable : poignée sur le bord droit ----------

    private const double MinWidgetWidth = 260, MaxWidgetWidth = 480;

    private void OnWidthDrag(object sender, System.Windows.Controls.Primitives.DragDeltaEventArgs e) =>
        Width = Math.Clamp(Width + e.HorizontalChange, MinWidgetWidth, MaxWidgetWidth);

    private void OnWidthDragDone(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        _settings.Width = Math.Round(Width);
        SaveSettings();
    }

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
            SaveSettings();   // position mémorisée tout de suite (le widget peut être arrêté sans fermeture normale)
        }
    }

    private void OnToggleTopmost(object sender, RoutedEventArgs e)
    {
        Topmost = !Topmost;
        ApplyTopmostVisual();
        SaveSettings();
    }

    private void ApplyTopmostVisual()
    {
        MenuTopmost.IsChecked = Topmost;
        PinBtn.Content = Topmost ? "" : "";   // épingle / épingle barrée
        PinBtn.ToolTip = Topmost ? "Toujours au premier plan (activé)" : "Toujours au premier plan (désactivé)";
    }

    private void OnOpacity(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string tag } &&
            double.TryParse(tag, System.Globalization.CultureInfo.InvariantCulture, out var o))
        {
            Opacity = o;
            SaveSettings();
        }
    }

    private void OnMinimize(object sender, RoutedEventArgs e)
    {
        // Le widget n'a pas de bouton dans la barre des tâches : on l'y affiche le temps qu'il est réduit.
        ShowInTaskbar = true;
        WindowState = WindowState.Minimized;
    }

    private void OnQuit(object sender, RoutedEventArgs e) => Close();

    // ---------- Ventilateur de la carte graphique ----------

    private void OnFanModeClick(object sender, RoutedEventArgs e)
    {
        if (FanAuto.IsChecked == true) { SetFanAuto(null); return; }

        // Passage en manuel : on part de la vitesse actuelle (entre 30 et 100 %, par pas de 5).
        _fanManual = true;
        FanSlider.IsEnabled = true;
        var start = Math.Clamp(Math.Round((_lastGpuFanPct ?? 50) / 5) * 5, 30, 100);
        FanSlider.Value = start;
        FanTarget.Text = $"{start:0} %";
        FanTarget.ToolTip = null;
        ApplyFan();
    }

    private void OnFanSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_fanManual) return;
        FanTarget.Text = $"{e.NewValue:0} %";
        _fanApply.Stop();   // n'applique qu'une fois le curseur stabilisé
        _fanApply.Start();
    }

    private void ApplyFan()
    {
        if (!_fanManual || _reader is not { } r) return;
        var v = (float)FanSlider.Value;
        Task.Run(() =>
        {
            try { r.SetGpuFan(v); }
            catch (Exception ex) { Dispatcher.Invoke(() => SetFanAuto("Réglage refusé : " + ex.Message)); }
        });
    }

    private void SetFanAuto(string? reason)
    {
        _fanManual = false;
        _fanApply.Stop();
        FanAuto.IsChecked = true;
        FanSlider.IsEnabled = false;
        FanTarget.Text = reason == null ? "" : "Auto ⚠";
        FanTarget.ToolTip = reason;
        if (_reader is { } r) Task.Run(() => { try { r.SetGpuFanAuto(); } catch { } });
    }

    // ---------- Mode Boost ----------

    private readonly GameBoost _boost = new();
    private static readonly Brush BoostOff = Freeze(new SolidColorBrush(Color.FromArgb(0x1F, 0xFF, 0xB3, 0x47)));
    private static readonly Brush BoostOn = Freeze(new SolidColorBrush(Color.FromArgb(0x59, 0xFF, 0xB3, 0x47)));
    private static readonly Brush BoostBorder = Freeze(new SolidColorBrush(Color.FromArgb(0xB3, 0xFF, 0xB3, 0x47)));

    public sealed record StepView(string Icon, Brush IconBrush, string Title, string Detail);

    private async void OnBoostClick(object sender, RoutedEventArgs e)
    {
        BoostBtn.IsEnabled = false;
        try
        {
            if (_boost.Active)
            {
                var summary = await Task.Run(_boost.Stop);
                ShowBoostOff("Boost désactivé", summary);
                return;
            }

            BoostText.Text = "Recherche du jeu…";
            var report = await Task.Run(_boost.Start);
            if (report == null)
            {
                ShowBoostOff("Aucun jeu détecté",
                    "Lance ton jeu (et une partie ou le menu), puis reclique sur Boost.");
                return;
            }

            BoostText.Text = "Boost actif · cliquer pour arrêter";
            BoostBtn.Background = BoostOn;
            _timer.Interval = TimeSpan.FromSeconds(2);   // le widget se fait discret pendant le jeu
            BoostGame.Text = $"🎮 {report.Game}";
            BoostHow.Text = report.Detection;
            BoostSteps.ItemsSource = report.Steps.Select(s => s.State switch
            {
                GameBoost.State.Ok => new StepView("✓", Green, s.Title, s.Detail),
                GameBoost.State.Already => new StepView("•", Amber, s.Title, s.Detail),
                _ => new StepView("✕", Red, s.Title, s.Detail),
            }).ToList();
            BoostPanel.Visibility = Visibility.Visible;
        }
        catch (Exception ex) { ShowBoostOff("Erreur du Boost", ex.Message); }
        finally { BoostBtn.IsEnabled = true; }
    }

    private void ShowBoostOff(string title, string detail)
    {
        BoostText.Text = "Boost jeu";
        BoostBtn.Background = BoostOff;
        _timer.Interval = TimeSpan.FromSeconds(1);
        BoostGame.Text = title;
        BoostHow.Text = detail;
        BoostSteps.ItemsSource = null;
        BoostPanel.Visibility = Visibility.Visible;
        _ = HidePanelLater();
    }

    private async Task HidePanelLater()
    {
        await Task.Delay(8000);
        if (!_boost.Active) BoostPanel.Visibility = Visibility.Collapsed;
    }

    private void CheckBoostGame()
    {
        // Le jeu a été fermé : on annule le Boost automatiquement.
        if (_boost.Active && _boost.GameExited())
            ShowBoostOff("Jeu fermé · Boost arrêté", _boost.Stop());
    }

    private async void OnCleanMemory(object sender, RoutedEventArgs e)
    {
        CleanBtn.IsEnabled = false;
        CleanText.Text = "Libération en cours…";
        try
        {
            var r = await Task.Run(MemoryCleaner.Clean);
            CleanText.Text = r.FreedGB >= 0.05
                ? $"{r.FreedGB:0.0} Go libérés · {r.FreeAfterGB:0.0} Go libres"
                : $"Déjà optimisée · {r.FreeAfterGB:0.0} Go libres";
            await Refresh();
        }
        catch (Exception ex)
        {
            CleanText.Text = "Échec de la libération";
            ShowStatus(ex.Message);
        }
        await Task.Delay(6000);
        CleanText.Text = "Libérer la mémoire";
        CleanBtn.IsEnabled = true;
    }

    private void OnToggleStartup(object sender, RoutedEventArgs e)
    {
        var exe = Environment.ProcessPath!;
        // Tâche planifiée à l'ouverture de session avec droits élevés : pas d'invite UAC au démarrage.
        var ok = MenuStartup.IsChecked
            ? RunSchtasks($"/Create /TN \"{TaskName}\" /TR \"\\\"{exe}\\\"\" /SC ONLOGON /RL HIGHEST /F /DELAY 0000:20") == 0
            : RunSchtasks($"/Delete /TN \"{TaskName}\" /F") == 0;
        if (ok && MenuStartup.IsChecked) RemoveTaskTimeLimit();
        if (!ok)
        {
            MenuStartup.IsChecked = !MenuStartup.IsChecked;
            ShowStatus("Impossible de modifier le démarrage automatique.");
        }
    }

    /// <summary>Par défaut, Windows arrête une tâche planifiée après 72 h : on retire cette limite.</summary>
    private static void RemoveTaskTimeLimit()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("powershell.exe",
                $"-NoProfile -Command \"Set-ScheduledTask -TaskName '{TaskName}' -Settings (New-ScheduledTaskSettingsSet -ExecutionTimeLimit 0 -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries)\"")
            { CreateNoWindow = true, UseShellExecute = false })!;
            p.WaitForExit(15000);
        }
        catch { /* non critique */ }
    }

    private static bool StartupEnabled() => RunSchtasks($"/Query /TN \"{TaskName}\"") == 0;

    private static int RunSchtasks(string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("schtasks.exe", args)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            })!;
            p.WaitForExit(10000);
            return p.ExitCode;
        }
        catch { return -1; }
    }

    // ---------- Réglages ----------

    private sealed class Settings
    {
        public double? Left { get; set; }
        public double? Top { get; set; }
        public bool Topmost { get; set; } = true;
        public double Opacity { get; set; } = 1.0;
        public double? Width { get; set; }
        public bool GameOverlay { get; set; } = true;
        public double? OverlayLeft { get; set; }
        public double? OverlayTop { get; set; }
    }

    private void LoadSettings()
    {
        try
        {
            if (File.Exists(SettingsPath))
                _settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsPath)) ?? new();
        }
        catch { _settings = new(); }

        Topmost = _settings.Topmost;
        Opacity = Math.Clamp(_settings.Opacity, 0.3, 1.0);
        if (_settings.Width is double w && w >= MinWidgetWidth && w <= MaxWidgetWidth) Width = w;
        ApplyTopmostVisual();
        MenuStartup.IsChecked = StartupEnabled();
        MenuGameOverlay.IsChecked = _settings.GameOverlay;

        var wa = SystemParameters.WorkArea;
        if (_settings.Left is double l && _settings.Top is double t &&
            l > SystemParameters.VirtualScreenLeft - 100 && l < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 50 &&
            t > SystemParameters.VirtualScreenTop - 50 && t < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 50)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = l; Top = t;
        }
        else
        {
            // Par défaut : en haut à droite de l'écran principal.
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = wa.Right - Width - 12;
            Top = wa.Top + 12;
        }
    }

    private void SaveSettings()
    {
        try
        {
            _settings.Left = Left;
            _settings.Top = Top;
            _settings.Topmost = Topmost;
            _settings.Opacity = Opacity;
            if (_overlay is { IsLoaded: true } o) { _settings.OverlayLeft = o.Left; _settings.OverlayTop = o.Top; }
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(_settings));
        }
        catch { /* réglages non critiques */ }
    }

    // ---------- Widget de jeu (FPS + consommation) ----------

    private FrameCounter? _frames;
    private GameOverlay? _overlay;
    private Snapshot? _lastSnapshot;
    private readonly DispatcherTimer _fpsTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Dictionary<int, (bool IsGame, DateTime CheckedAt)> _gameCheck = new();
    private int _dismissedPid;
    private bool _detecting;

    private async void StartGameOverlay()
    {
        try { _frames = await Task.Run(() => new FrameCounter()); }
        catch (Exception ex) { ShowStatus("Compteur de FPS indisponible : " + ex.Message); return; }
        _fpsTimer.Tick += async (_, _) => await GameTick();
        _fpsTimer.Start();
    }

    private async Task GameTick()
    {
        if (_frames == null || _detecting) return;

        // Partie en cours : mise à jour, ou fermeture si le jeu est quitté.
        if (_overlay is { Pid: > 0 } o && o.IsVisible)
        {
            if (ProcessGone(o.Pid)) { EndGame(); return; }
            o.Update(_frames.Get(o.Pid), _lastSnapshot?.CpuPower, _lastSnapshot?.GpuPower);
            return;
        }
        if (!_settings.GameOverlay) return;

        // Pas de partie : cherche un programme qui affiche beaucoup d'images et qui ressemble à un jeu.
        _detecting = true;
        try
        {
            var candidates = _frames.Active().Where(a => a.Fps >= 15 && a.Pid != _dismissedPid).Select(a => a.Pid).ToList();
            if (_boost.Active && _boost.GamePid != 0) candidates.Insert(0, _boost.GamePid);
            if (candidates.Count == 0) return;

            var found = await Task.Run(() => candidates.Select(pid => (pid, game: IsGame(pid))).FirstOrDefault(x => x.game != null));
            if (found.game == null) return;

            _overlay ??= CreateOverlay();
            _overlay.Begin(found.pid, found.game);
        }
        finally { _detecting = false; }
    }

    /// <summary>Nom du jeu, ou null si le programme n'en est pas un.</summary>
    private string? IsGame(int pid)
    {
        (bool IsGame, DateTime CheckedAt) c;
        lock (_gameCheck) _gameCheck.TryGetValue(pid, out c);
        // Un programme écarté n'est réexaminé qu'après 30 s (un jeu qui charge sollicite peu la carte).
        if (c.CheckedAt != default && !c.IsGame && DateTime.Now - c.CheckedAt < TimeSpan.FromSeconds(30)) return null;
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            bool game = !GameBoost.IsSystemOrSelf(p) &&
                        (c.IsGame || pid == _boost.GamePid || GameBoost.IsInGameFolder(p) ||
                         GameBoost.GpuUsageByPid().GetValueOrDefault(pid) >= 10);
            lock (_gameCheck) _gameCheck[pid] = (game, DateTime.Now);
            return game ? GameBoost.FriendlyName(p) : null;
        }
        catch { return null; }
    }

    private GameOverlay CreateOverlay()
    {
        var o = new GameOverlay { Opacity = Opacity };
        var wa = SystemParameters.WorkArea;
        o.WindowStartupLocation = WindowStartupLocation.Manual;
        o.Left = _settings.OverlayLeft is double l && l > SystemParameters.VirtualScreenLeft - 100 &&
                 l < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 50 ? l : wa.Left + 12;
        o.Top = _settings.OverlayTop is double t && t > SystemParameters.VirtualScreenTop - 50 &&
                t < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 50 ? t : wa.Top + 12;
        o.HiddenByUser += () => { _dismissedPid = o.Pid; SaveSettings(); };
        o.LocationChanged += (_, _) => { _settings.OverlayLeft = o.Left; _settings.OverlayTop = o.Top; };
        return o;
    }

    private void EndGame()
    {
        if (_overlay == null) return;
        SaveSettings();
        _overlay.Hide();
        _dismissedPid = 0;
    }

    private static bool ProcessGone(int pid)
    {
        try { using var p = System.Diagnostics.Process.GetProcessById(pid); return p.HasExited; }
        catch { return true; }
    }

    private void OnToggleGameOverlay(object sender, RoutedEventArgs e)
    {
        _settings.GameOverlay = MenuGameOverlay.IsChecked;
        if (!_settings.GameOverlay) EndGame();
        SaveSettings();
    }

    private static Brush Freeze(SolidColorBrush b) { b.Freeze(); return b; }
}
