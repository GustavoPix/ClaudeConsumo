using System.Windows;

namespace ClaudeConsumo;

public partial class App : Application
{
    private Mutex? _single;
    private TaskbarWidget? _widget;
    private TaskbarHost? _host;

    protected override void OnStartup(StartupEventArgs e)
    {
        _single = new Mutex(true, "ClaudeConsumo.SingleInstance", out bool isNew);
        if (!isNew)
        {
            Shutdown();
            return;
        }
        base.OnStartup(e);

        _widget = new TaskbarWidget();
        _host = new TaskbarHost(_widget);
        _host.Start();
        _widget.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _host?.Dispose();
        _widget?.Stop();
        base.OnExit(e);
    }
}
