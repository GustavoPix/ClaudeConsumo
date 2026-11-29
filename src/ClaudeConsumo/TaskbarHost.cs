using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ClaudeConsumo;

/// <summary>
/// Hospeda o <see cref="TaskbarWidget"/> como janela <b>filha</b> do <c>Shell_TrayWnd</c>.
/// Sendo parte da barra de tarefas, o widget herda a ordem Z, a visibilidade e o movimento
/// dela: some junto quando a barra se oculta, fica atrás de apps em tela cheia e acompanha
/// a barra se ela estiver no topo. A posição (esquerda/direita) vem de <see cref="AppSettings"/>.
/// </summary>
public sealed class TaskbarHost : IDisposable
{
    private readonly TaskbarWidget _widget;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private HwndSource? _source;
    private IntPtr _tray;
    private (int X, int Y, int W, int H) _placed;

    // Botão de Widgets (clima) do Windows 11: não tem HWND, é lido por UI Automation
    // em segundo plano e guardado em coordenadas de tela.
    private static readonly TimeSpan WidgetsScanEvery = TimeSpan.FromSeconds(3);
    private Native.RECT? _widgetsButton;
    private DateTime _widgetsScannedAt = DateTime.MinValue;
    private bool _scanning;

    public TaskbarHost(TaskbarWidget widget)
    {
        _widget = widget;
        _widget.HostHwnd = () => _source?.Handle ?? IntPtr.Zero;
        _widget.PositionChanged += () => { _widgetsScannedAt = DateTime.MinValue; Tick(); };
        _widget.SizeChanged += (_, _) => Reposition();
        _timer.Tick += (_, _) => Tick();
    }

    public void Start()
    {
        Tick();
        _timer.Start();
    }

    private void Tick()
    {
        var tray = Native.FindWindow("Shell_TrayWnd", null);
        if (tray == IntPtr.Zero)
        {
            // Explorer fora do ar: espera a barra voltar
            DestroySource();
            return;
        }

        var hwnd = _source?.Handle ?? IntPtr.Zero;
        if (_source is null || tray != _tray || !Native.IsWindow(hwnd) || Native.GetParent(hwnd) != tray)
            Attach(tray);

        if (AppSettings.Current.Position == WidgetPosition.Left) ScanWidgetsButton();
        Reposition();
    }

    private void Attach(IntPtr tray)
    {
        DestroySource();
        _tray = tray;
        _placed = default;

        var p = new HwndSourceParameters("ClaudeConsumo")
        {
            ParentWindow = tray,
            WindowStyle = Native.WS_CHILD | Native.WS_VISIBLE | Native.WS_CLIPSIBLINGS,
            ExtendedWindowStyle = Native.WS_EX_NOACTIVATE,
            UsesPerPixelTransparency = true,
            PositionX = 0,
            PositionY = 0,
            Width = 1,
            Height = 1,
        };
        _source = new HwndSource(p) { SizeToContent = SizeToContent.Manual };
        if (_source.CompositionTarget is { } ct) ct.BackgroundColor = Colors.Transparent;
        _source.RootVisual = _widget;
        TaskbarWidget.Debug($"host: anexado à barra {tray:X} (hwnd {_source.Handle:X})");
    }

    private void DestroySource()
    {
        if (_source is null) return;
        try
        {
            _source.RootVisual = null;
            _source.Dispose();
        }
        catch (Exception ex) { TaskbarWidget.Debug("host: dispose " + ex.Message); }
        _source = null;
        _tray = IntPtr.Zero;
    }

    /// <summary>Calcula a posição em coordenadas do cliente da barra de tarefas.</summary>
    private void Reposition()
    {
        if (_source is null || _tray == IntPtr.Zero) return;
        var tray = _tray;
        if (!Native.GetWindowRect(tray, out var tb) || !Native.GetClientRect(tray, out var cr)) return;

        double scale = Native.GetDpiForWindow(tray) / 96.0;
        if (scale <= 0) scale = 1;
        bool horizontal = tb.Width >= tb.Height;
        bool left = AppSettings.Current.Position == WidgetPosition.Left;
        int margin = (int)Math.Round(4 * scale);

        int w, h;
        if (horizontal)
        {
            h = cr.Height;
            double hDip = h / scale;
            if (Math.Abs(_widget.Height - hDip) > 0.5) _widget.Height = hDip;
            _widget.Width = double.NaN;
            _widget.Measure(new Size(double.PositiveInfinity, hDip));
            w = (int)Math.Ceiling(_widget.DesiredSize.Width * scale);
        }
        else
        {
            // Barra vertical (Win10 / ExplorerPatcher): ocupa a largura da barra
            w = cr.Width;
            _widget.Width = w / scale;
            _widget.Height = 48;
            _widget.Measure(new Size(w / scale, 48));
            h = (int)Math.Ceiling(48 * scale);
        }
        if (w <= 0 || h <= 0) return;

        int x, y;
        if (horizontal)
        {
            y = 0;
            x = left ? LeftX(tray, tb, margin) : RightX(tray, tb, cr, w, margin, scale);
        }
        else
        {
            x = 0;
            y = left ? (int)(64 * scale) : cr.Height - h - (int)(120 * scale);
        }
        x = Math.Clamp(x, 0, Math.Max(0, cr.Width - w));
        y = Math.Clamp(y, 0, Math.Max(0, cr.Height - h));

        var hwnd = _source.Handle;
        bool onTop = Native.GetWindow(tray, Native.GW_CHILD) == hwnd;
        if (_placed == (x, y, w, h) && onTop) return;

        // HWND_TOP: fica acima do conteúdo XAML da barra (DesktopWindowContentBridge)
        Native.SetWindowPos(hwnd, Native.HWND_TOP, x, y, w, h, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
        if (_placed != (x, y, w, h))
            TaskbarWidget.Debug($"host: {(left ? "esquerda" : "direita")} x={x} y={y} {w}x{h} barra={tb.Left},{tb.Top},{tb.Right},{tb.Bottom}");
        _placed = (x, y, w, h);
    }

    /// <summary>Direita: logo à esquerda da área de notificação (bandeja + relógio).</summary>
    private static int RightX(IntPtr tray, Native.RECT tb, Native.RECT cr, int w, int margin, double scale)
    {
        var notify = Native.FindWindowEx(tray, IntPtr.Zero, "TrayNotifyWnd", null);
        if (notify != IntPtr.Zero && Native.GetWindowRect(notify, out var nr) && nr.Width > 0)
            return nr.Left - tb.Left - w - margin;
        return cr.Width - w - (int)(260 * scale);
    }

    /// <summary>
    /// Esquerda: na borda esquerda, depois do botão de Widgets (clima) se ele estiver ali,
    /// ou depois do botão Iniciar quando os ícones estão alinhados à esquerda.
    /// </summary>
    private int LeftX(IntPtr tray, Native.RECT tb, int margin)
    {
        int x = margin;
        int third = tb.Left + tb.Width / 3;

        if (WidgetsEnabled() && _widgetsButton is { } wb && wb.Width > 0 && wb.Left < third)
            x = Math.Max(x, wb.Right - tb.Left + margin);

        var start = Native.FindWindowEx(tray, IntPtr.Zero, "Start", null);
        if (start != IntPtr.Zero && Native.GetWindowRect(start, out var sr) && sr.Width > 0 && sr.Left - tb.Left < sr.Width)
            x = Math.Max(x, sr.Right - tb.Left + margin);

        return x;
    }

    private static bool WidgetsEnabled()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced");
            // Sem o valor, o padrão do Windows 11 é ligado
            return k?.GetValue("TaskbarDa") is not int v || v != 0;
        }
        catch { return false; }
    }

    private void ScanWidgetsButton()
    {
        if (_scanning || DateTime.UtcNow - _widgetsScannedAt < WidgetsScanEvery) return;
        if (!WidgetsEnabled()) { _widgetsButton = null; return; }

        _scanning = true;
        _widgetsScannedAt = DateTime.UtcNow;
        var tray = _tray;
        // UI Automation fora da thread da UI: nossa janela é filha da barra, então uma
        // chamada síncrona daqui para o Explorer poderia travar as duas.
        Task.Run(() =>
        {
            Native.RECT? found = null;
            try
            {
                var el = AutomationElement.FromHandle(tray)?.FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.AutomationIdProperty, "WidgetsButton"));
                if (el is not null)
                {
                    var r = el.Current.BoundingRectangle;
                    if (!r.IsEmpty && r.Width > 0)
                        found = new Native.RECT { Left = (int)r.Left, Top = (int)r.Top, Right = (int)r.Right, Bottom = (int)r.Bottom };
                }
            }
            catch (Exception ex) { TaskbarWidget.Debug("host: UIA " + ex.Message); }

            _widget.Dispatcher.BeginInvoke(() =>
            {
                _scanning = false;
                if (!Equals(found, _widgetsButton))
                {
                    _widgetsButton = found;
                    TaskbarWidget.Debug(found is { } f ? $"host: botão de Widgets em {f.Left}..{f.Right}" : "host: sem botão de Widgets");
                    Reposition();
                }
            });
        });
    }

    public void Dispose()
    {
        _timer.Stop();
        DestroySource();
    }
}
