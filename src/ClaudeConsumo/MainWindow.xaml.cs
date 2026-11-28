using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ClaudeConsumo;

public partial class MainWindow : Window
{
    private static readonly CultureInfo PtBr = new("pt-BR");
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppName = "ClaudeConsumo";

    /// <summary>Intervalo normal entre consultas à API de uso.</summary>
    private static readonly TimeSpan PollNormal = TimeSpan.FromMinutes(5);
    /// <summary>Espera após um 429 sem Retry-After; dobra a cada 429 seguido, até o teto.</summary>
    private static readonly TimeSpan BackoffStart = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan BackoffMax = TimeSpan.FromMinutes(30);
    /// <summary>Intervalo mínimo entre consultas pedidas por clique.</summary>
    private static readonly TimeSpan ManualMinGap = TimeSpan.FromSeconds(30);

    private readonly UsageService _service = new();
    private readonly ActivityMonitor _monitor = new();
    private readonly DispatcherTimer _animTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private readonly DispatcherTimer _activityTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly DispatcherTimer _placeTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _pollTimer = new() { Interval = TimeSpan.FromSeconds(15) };

    private sealed record Anim(BitmapSource[] Frames, TimeSpan[] Durations);

    private readonly Dictionary<ClawdState, Anim> _anims = [];
    private ActivityStatus _activity = new(ClawdState.Sleeping, null, null);
    private int _frame;
    private bool _busy;

    private UsageSnapshot? _last;
    private string? _error;
    private DateTimeOffset _lastRequest = DateTimeOffset.MinValue;
    private DateTimeOffset _nextPoll = DateTimeOffset.MinValue;
    private TimeSpan _backoff = TimeSpan.Zero;
    private IntPtr _hwnd;

    public MainWindow()
    {
        InitializeComponent();
        _anims[ClawdState.Working] = LoadAnim("clawd_working");
        _anims[ClawdState.Idle] = LoadAnim("clawd_idle");
        _anims[ClawdState.Waiting] = LoadAnim("clawd_waiting");
        _anims[ClawdState.Sleeping] = LoadAnim("clawd_sleeping");
        Clawd.Source = _anims[ClawdState.Sleeping].Frames[0];

        ApplyTheme();
        SystemEvents.UserPreferenceChanged += (_, _) => Dispatcher.Invoke(ApplyTheme);

        _animTimer.Tick += (_, _) => Animate();
        _placeTimer.Tick += (_, _) => { PlaceNearClock(); RenderTexts(); };
        _pollTimer.Tick += async (_, _) => { if (DateTimeOffset.Now >= _nextPoll) await RefreshAsync(); };
        _activityTimer.Tick += (_, _) => UpdateActivity();

        Loaded += async (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            var ex = (long)Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE);
            Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE,
                new IntPtr(ex | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE));
            AutoStartItem.IsChecked = IsAutoStartEnabled();
            HookItem.IsChecked = HookBridge.IsInstalled();
            PlaceNearClock();
            UpdateActivity();
            _activityTimer.Start();
            _animTimer.Start();
            _placeTimer.Start();
            await RefreshAsync();
            _pollTimer.Start();
        };
        SizeChanged += (_, _) => PlaceNearClock();
        Closed += (_, _) => _service.Dispose();
    }

    // ---------- Sprites ----------

    private static Anim LoadAnim(string name)
    {
        var sheet = new BitmapImage(new Uri($"pack://application:,,,/Assets/{name}.png"));
        int h = sheet.PixelHeight, w = 24, count = sheet.PixelWidth / w;
        var frames = new BitmapSource[count];
        for (int i = 0; i < count; i++)
        {
            var c = new CroppedBitmap(sheet, new Int32Rect(i * w, 0, w, h));
            c.Freeze();
            frames[i] = c;
        }

        // durações por quadro exportadas pelo Aseprite (JSON array)
        var durations = Enumerable.Repeat(TimeSpan.FromMilliseconds(180), count).ToArray();
        try
        {
            var info = Application.GetResourceStream(new Uri($"pack://application:,,,/Assets/{name}.json"));
            if (info is not null)
            {
                using var doc = System.Text.Json.JsonDocument.Parse(info.Stream);
                int i = 0;
                foreach (var f in doc.RootElement.GetProperty("frames").EnumerateArray())
                {
                    if (i >= count) break;
                    if (f.TryGetProperty("duration", out var d)) durations[i] = TimeSpan.FromMilliseconds(d.GetInt32());
                    i++;
                }
            }
        }
        catch { /* mantém 180 ms */ }
        return new Anim(frames, durations);
    }

    private void Animate()
    {
        var anim = _anims[_activity.State];
        _frame = (_frame + 1) % anim.Frames.Length;
        Clawd.Source = anim.Frames[_frame];
        _animTimer.Interval = anim.Durations[_frame];
    }

    private void UpdateActivity()
    {
        ActivityStatus next;
        try { next = _monitor.Evaluate(); }
        catch (Exception ex) { Debug("activity: " + ex.Message); return; }

        if (next.State != _activity.State)
        {
            Debug($"clawd: {_activity.State} -> {next.State} ({next.Project})");
            _activity = next;
            _frame = -1;
            Animate();
        }
        else
        {
            _activity = next;
        }
        RenderClawdText();
    }

    private void RenderClawdText()
    {
        var a = _activity;
        string ago = a.LastActivityUtc is { } l ? Ago(DateTime.UtcNow - l) : "";
        TipClawd.Text = a.State switch
        {
            ClawdState.Working => "🛠 Clawd está trabalhando" + (a.Project is { } p ? $" em {p}" : ""),
            ClawdState.Waiting => $"❗❓ Claude aguarda sua resposta em {a.Project}",
            ClawdState.Idle => $"🥱 Parado há {ago}",
            _ => a.LastActivityUtc is null ? "💤 Dormindo" : $"💤 Dormindo — sem atividade há {ago}",
        };
    }

    private static string Ago(TimeSpan d)
    {
        if (d.TotalMinutes < 1) return "menos de 1 min";
        if (d.TotalHours < 1) return $"{(int)d.TotalMinutes} min";
        if (d.TotalDays < 1) return $"{(int)d.TotalHours}h {d.Minutes:00}min";
        return $"{(int)d.TotalDays}d {d.Hours}h";
    }

    // ---------- Dados ----------

    private async Task RefreshAsync(bool manual = false)
    {
        if (_busy) return;
        var now = DateTimeOffset.Now;
        // Clique não fura o Retry-After nem consulta mais de uma vez a cada 30 s
        if (manual && (now < _nextPoll && _backoff > TimeSpan.Zero || now - _lastRequest < ManualMinGap))
        {
            RenderTexts();
            return;
        }

        _busy = true;
        _lastRequest = now;
        try
        {
            _last = await _service.FetchAsync();
            _error = null;
            _backoff = TimeSpan.Zero;
            _nextPoll = DateTimeOffset.Now + PollNormal;
        }
        catch (UsageException ex) when (ex.RateLimited)
        {
            _backoff = _backoff == TimeSpan.Zero ? BackoffStart
                : TimeSpan.FromTicks(Math.Min(_backoff.Ticks * 2, BackoffMax.Ticks));
            var wait = ex.RetryAfter > _backoff ? ex.RetryAfter.Value : _backoff;
            _nextPoll = DateTimeOffset.Now + wait;
            _error = ex.Message;
            Debug($"429 retry-after={ex.RetryAfter?.TotalSeconds}s esperando {wait.TotalSeconds}s");
        }
        catch (UsageException ex)
        {
            _error = ex.Message;
            _nextPoll = DateTimeOffset.Now + PollNormal;
        }
        catch (Exception ex)
        {
            _error = "Erro inesperado: " + ex.Message;
            _nextPoll = DateTimeOffset.Now + PollNormal;
        }
        finally
        {
            _busy = false;
            Debug(_error is null ? $"ok 5h={_last?.FiveHour} 7d={_last?.SevenDay}" : "erro: " + _error.ReplaceLineEndings(" "));
            RenderTexts();
        }
    }

    private void RenderTexts()
    {
        var s = _last;
        SetRow(FivePct, FiveBar, s?.FiveHour.Utilization, s is not null && _error is null);
        SetRow(WeekPct, WeekBar, s?.SevenDay.Utilization, s is not null && _error is null);
        if (_error is not null && s is null) { FivePct.Text = "!"; WeekPct.Text = "!"; }

        TipFiveUsage.Text = s is null ? "—" : $"{s.FiveHour.Utilization:0}% usado";
        TipFiveReset.Text = s is null ? "" :
            s.FiveHour.ResetsAt is { } r5 && r5 > DateTimeOffset.Now
                ? $"Reseta às {r5:HH:mm} ({Countdown(r5)})"
                : "Sem sessão ativa — começa no próximo uso";
        TipWeekUsage.Text = s is null ? "—" : $"{s.SevenDay.Utilization:0}% usado";
        TipWeekReset.Text = s?.SevenDay.ResetsAt is { } r7
            ? $"Reseta {r7.ToString("ddd, dd/MM 'às' HH:mm", PtBr)} ({Countdown(r7)})"
            : "";

        var next = _nextPoll > DateTimeOffset.Now ? $"próxima consulta às {_nextPoll:HH:mm}" : "consultando…";
        if (_error is not null)
        {
            TipStatus.Text = s is null
                ? $"⚠ {_error}{Environment.NewLine}{next}"
                : $"⚠ {_error} Mostrando dados de {s.FetchedAt:HH:mm}; {next}.";
        }
        else
        {
            TipStatus.Text = s is null ? "Carregando…" : $"Atualizado às {s.FetchedAt:HH:mm} · {next}";
        }
    }

    private void SetRow(System.Windows.Controls.TextBlock pct, System.Windows.Controls.Border bar, double? value, bool ok)
    {
        if (value is not { } v || !ok && _last is null)
        {
            pct.Text = "--%";
            bar.Width = 0;
            return;
        }
        pct.Text = $"{v:0}%";
        var clamped = Math.Clamp(v, 0, 100);
        bar.Width = 34 * clamped / 100.0;
        var brush = clamped >= 80 ? new SolidColorBrush(Color.FromRgb(0xE5, 0x53, 0x4B))
                  : clamped >= 50 ? new SolidColorBrush(Color.FromRgb(0xE8, 0xA3, 0x3D))
                  : new SolidColorBrush(Color.FromRgb(0xD9, 0x77, 0x57));
        bar.Background = brush;
        pct.Foreground = clamped >= 80 ? brush : (Brush)Foreground;
    }

    private static string Countdown(DateTimeOffset when)
    {
        var d = when - DateTimeOffset.Now;
        if (d <= TimeSpan.Zero) return "agora";
        if (d.TotalDays >= 1) return $"em {(int)d.TotalDays}d {d.Hours}h";
        if (d.TotalHours >= 1) return $"em {(int)d.TotalHours}h {d.Minutes:00}min";
        return $"em {Math.Max(1, (int)Math.Ceiling(d.TotalMinutes))}min";
    }

    // ---------- Tema ----------

    private void ApplyTheme()
    {
        bool light = false;
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            light = k?.GetValue("SystemUsesLightTheme") is int v && v == 1;
        }
        catch { /* usa tema escuro */ }

        var fg = light ? Color.FromRgb(0x1B, 0x1B, 0x1B) : Colors.White;
        Foreground = new SolidColorBrush(fg);
        FiveTrack.Background = WeekTrack.Background = new SolidColorBrush(fg);
        RenderTexts();
    }

    // ---------- Posição ao lado do relógio ----------

    private void PlaceNearClock()
    {
        if (_hwnd == IntPtr.Zero) return;
        // Com o menu ou o tooltip abertos, não reafirma o "sempre no topo": senão o widget
        // passa por cima do popup (ambos são janelas topmost).
        if (Root.ContextMenu?.IsOpen == true || Tip.IsOpen) return;

        var tray = Native.FindWindow("Shell_TrayWnd", null);
        if (tray == IntPtr.Zero || !Native.GetWindowRect(tray, out var tb)) return;

        if (IsForegroundFullscreen())
        {
            if (IsVisible) Hide();
            return;
        }
        if (!IsVisible) Show();

        double scale = Native.GetDpiForWindow(_hwnd) / 96.0;
        if (scale <= 0) scale = 1;

        // Altura igual à barra de tarefas (horizontal)
        bool horizontal = tb.Width >= tb.Height;
        double targetH = horizontal ? tb.Height / scale : 48;
        if (Math.Abs(Height - targetH) > 0.5) Height = targetH;

        int w = (int)Math.Ceiling(ActualWidth * scale);
        int h = (int)Math.Ceiling(ActualHeight * scale);
        if (w == 0 || h == 0) return;

        int x, y;
        var notify = Native.FindWindowEx(tray, IntPtr.Zero, "TrayNotifyWnd", null);
        if (horizontal && notify != IntPtr.Zero && Native.GetWindowRect(notify, out var nr) && nr.Width > 0)
        {
            x = nr.Left - w - (int)(4 * scale);
            y = tb.Top + (tb.Height - h) / 2;
        }
        else if (horizontal)
        {
            x = tb.Right - w - (int)(260 * scale);
            y = tb.Top + (tb.Height - h) / 2;
        }
        else
        {
            // barra vertical: logo acima do relógio
            x = tb.Left + (tb.Width - w) / 2;
            y = tb.Bottom - h - (int)(120 * scale);
        }

        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, x, y, 0, 0,
            Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
    }

    private static readonly bool DebugOn = Environment.GetEnvironmentVariable("CLAUDECONSUMO_DEBUG") == "1";
    private static void Debug(string msg)
    {
        if (!DebugOn) return;
        try { System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ClaudeConsumo.log"), $"{DateTime.Now:HH:mm:ss} {msg}" + Environment.NewLine); } catch { }
    }

    private bool IsForegroundFullscreen()
    {
        // Mesmo critério que o Windows usa para silenciar notificações:
        // 3 = jogo D3D em tela cheia, 4 = modo apresentação. (2 = "ocupado" dispara
        // com janelas comuns que cobrem o monitor, então é ignorado.)
        if (Native.SHQueryUserNotificationState(out int state) != 0) return false;
        return state is 3 or 4;
    }

    // ---------- Interação ----------

    private async void Root_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) => await RefreshAsync(manual: true);

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync(manual: true);

    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    private void AutoStart_Click(object sender, RoutedEventArgs e)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (AutoStartItem.IsChecked)
            k.SetValue(AppName, $"\"{Environment.ProcessPath}\"");
        else
            k.DeleteValue(AppName, false);
    }

    private void Hook_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (HookItem.IsChecked) HookBridge.Install(); else HookBridge.Uninstall();
        }
        catch (Exception ex)
        {
            MessageBox.Show("Não foi possível alterar ~/.claude/settings.json:" + Environment.NewLine + ex.Message, "Claude Consumo",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        HookItem.IsChecked = HookBridge.IsInstalled();
    }

    private static bool IsAutoStartEnabled()
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey);
        return k?.GetValue(AppName) is string;
    }
}
