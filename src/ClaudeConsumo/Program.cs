namespace ClaudeConsumo;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // Modo hook: chamado pelo Claude Code, grava o aviso e sai sem abrir janela.
        if (args.Contains("--hook")) return HookBridge.HandleHook();

        if (args.Contains("--install-hook")) { HookBridge.Install(); return 0; }
        if (args.Contains("--uninstall-hook")) { HookBridge.Uninstall(); return 0; }
        if (args.Contains("--enable-startup")) { StartupManager.Enable(); StartupManager.EnsureStartMenuShortcut(); return 0; }
        if (args.Contains("--disable-startup")) { StartupManager.Disable(); return 0; }

        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
