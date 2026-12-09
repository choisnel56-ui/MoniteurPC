using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace MoniteurPC;

/// <summary>Petit widget affiché pendant une partie : FPS et consommation du PC.</summary>
public partial class GameOverlay : Window
{
    private static readonly Brush TextBrush = Freeze(Color.FromRgb(0xF3, 0xED, 0xED));
    private static readonly Brush AmberBrush = Freeze(Color.FromRgb(0xFF, 0xB3, 0x47));
    private static readonly Brush MutedBrush = Freeze(Color.FromRgb(0x9A, 0x8E, 0x90));
    private const int HistorySeconds = 60;
    private const double WarmupSeconds = 5;   // le minimum ignore le chargement du début

    private readonly Queue<double> _history = new();
    private DateTime _start, _lastUpdate;
    private double _fpsSum, _energyWh;
    private int _fpsSamples;
    private double? _min;

    public int Pid { get; private set; }

    /// <summary>L'utilisateur a masqué le widget pour cette partie.</summary>
    public event Action? HiddenByUser;

    public GameOverlay() => InitializeComponent();

    public void Begin(int pid, string game)
    {
        Pid = pid;
        GameName.Text = game;
        GameName.ToolTip = game;
        Reset();
        if (!IsVisible) Show();
    }

    private void Reset()
    {
        _start = _lastUpdate = DateTime.Now;
        _fpsSum = _energyWh = 0;
        _fpsSamples = 0;
        _min = null;
        _history.Clear();
        FpsLine.Points = new PointCollection();
        Avg.Text = Low1.Text = Min.Text = "—";
        Energy.Text = "0 Wh";
    }

    public void Update(FpsStats? f, float? cpuW, float? gpuW)
    {
        var now = DateTime.Now;
        var dt = Math.Min((now - _lastUpdate).TotalSeconds, 5);
        _lastUpdate = now;
        var elapsed = now - _start;
        Elapsed.Text = elapsed.TotalHours >= 1 ? elapsed.ToString(@"h\:mm\:ss") : elapsed.ToString(@"m\:ss");

        // --- FPS ---
        if (f == null)
        {
            Fps.Text = "—";
            Fps.Foreground = MutedBrush;
            FrameTime.Text = "en pause";
            Api.Text = "";
        }
        else
        {
            Fps.Text = $"{f.Fps:0}";
            Fps.Foreground = f.Fps < 30 ? AmberBrush : TextBrush;
            FrameTime.Text = $"{f.FrameTimeMs:0.0} ms";
            Api.Text = f.Source;
            Low1.Text = $"{f.Low1:0}";
            Low1.Foreground = f.Low1 < 30 ? AmberBrush : TextBrush;

            _fpsSum += f.Fps;
            _fpsSamples++;
            Avg.Text = $"{_fpsSum / _fpsSamples:0}";
            if (elapsed.TotalSeconds >= WarmupSeconds && f.Fps > 0)
            {
                _min = Math.Min(_min ?? double.MaxValue, f.Fps);
                Min.Text = $"{_min:0}";
                Min.Foreground = _min < 30 ? AmberBrush : TextBrush;
            }
        }
        _history.Enqueue(f?.Fps ?? 0);
        while (_history.Count > HistorySeconds) _history.Dequeue();
        DrawHistory();

        // --- Consommation ---
        CpuW.Text = cpuW is float c ? $"{c:0} W" : "—";
        GpuW.Text = gpuW is float g ? $"{g:0} W" : "—";
        float? total = cpuW + gpuW ?? cpuW ?? gpuW;
        TotalW.Text = total is float t ? $"{t:0} W" : "—";
        if (total is float tw)
        {
            _energyWh += tw * dt / 3600;
            Energy.Text = _energyWh >= 1000 ? $"{_energyWh / 1000:0.00} kWh" : $"{_energyWh:0} Wh";
        }
        Efficiency.Text = f != null && total is float w && w > 1 ? $"{f.Fps / w:0.00} FPS/W" : "— FPS/W";
    }

    private void DrawHistory()
    {
        double width = Math.Max(1, ActualWidth - 16 - 24 - 2);   // largeur de la courbe (marges + bordure)
        const double height = 34;
        var max = Math.Max(30, _history.DefaultIfEmpty(0).Max() * 1.15);
        ScaleMax.Text = $"{max / 1.15:0}";
        var pts = new PointCollection(_history.Count);
        int i = 0, offset = HistorySeconds - _history.Count;
        foreach (var v in _history)
        {
            pts.Add(new Point((offset + i) * width / (HistorySeconds - 1), height - 2 - v / max * (height - 6)));
            i++;
        }
        FpsLine.Points = pts;
    }

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void OnReset(object sender, RoutedEventArgs e) => Reset();

    private void OnHide(object sender, RoutedEventArgs e)
    {
        Hide();
        HiddenByUser?.Invoke();
    }

    private static Brush Freeze(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
}
