using System.Diagnostics;
using System.IO;
using System.Security;
using Microsoft.Win32;

namespace ClaudeConsumo;

/// <summary>
/// Inicialização com o Windows.
/// <para>Principal: uma tarefa no Agendador de Tarefas disparada no logon do usuário (com
/// 10 s de atraso, para a barra de tarefas já estar pronta). Não depende do Explorer
/// processar a chave Run, que pode ser pulada no login.</para>
/// <para>Reserva: a entrada na chave HKCU\...\Run. Como o app é de instância única,
/// os dois mecanismos juntos nunca abrem duas cópias.</para>
/// </summary>
public static class StartupManager
{
    private const string TaskName = "ClaudeConsumo";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "ClaudeConsumo";

    private static string ExePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "ClaudeConsumo.exe");

    public static bool IsEnabled() => TaskExists() || RunKeyExists();

    public static void Enable()
    {
        using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
            k.SetValue(RunValue, $"\"{ExePath}\"");
        CreateTask();
    }

    public static void Disable()
    {
        using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
            k.DeleteValue(RunValue, false);
        if (TaskExists()) Schtasks($"/Delete /TN \"{TaskName}\" /F");
    }

    /// <summary>Atualiza o caminho do executável se o app foi movido (mantém o que estiver ativo).</summary>
    public static void Refresh()
    {
        try
        {
            if (RunKeyExists())
            {
                using var k = Registry.CurrentUser.CreateSubKey(RunKey);
                if (k.GetValue(RunValue) as string != $"\"{ExePath}\"") k.SetValue(RunValue, $"\"{ExePath}\"");
            }
            if (RunKeyExists() && !TaskExists()) CreateTask();
        }
        catch { /* melhor esforço */ }
    }

    private static bool RunKeyExists()
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey);
        return k?.GetValue(RunValue) is string;
    }

    private static bool TaskExists() => Schtasks($"/Query /TN \"{TaskName}\"").ExitCode == 0;

    private static void CreateTask()
    {
        var user = SecurityElement.Escape($"{Environment.UserDomainName}\\{Environment.UserName}");
        var exe = SecurityElement.Escape(ExePath);
        var dir = SecurityElement.Escape(Path.GetDirectoryName(ExePath) ?? "");
        var xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Description>Abre o widget Claude Consumo na barra de tarefas ao entrar no Windows.</Description>
              </RegistrationInfo>
              <Triggers>
                <LogonTrigger>
                  <Enabled>true</Enabled>
                  <UserId>{user}</UserId>
                  <Delay>PT10S</Delay>
                </LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{user}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>LeastPrivilege</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>true</AllowHardTerminate>
                <StartWhenAvailable>true</StartWhenAvailable>
                <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>7</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{exe}</Command>
                  <WorkingDirectory>{dir}</WorkingDirectory>
                </Exec>
              </Actions>
            </Task>
            """;
        var tmp = Path.Combine(Path.GetTempPath(), "ClaudeConsumo.task.xml");
        File.WriteAllText(tmp, xml, System.Text.Encoding.Unicode);
        try
        {
            var r = Schtasks($"/Create /TN \"{TaskName}\" /XML \"{tmp}\" /F");
            if (r.ExitCode != 0) throw new InvalidOperationException("Não foi possível criar a tarefa agendada: " + r.Output.Trim());
        }
        finally
        {
            try { File.Delete(tmp); } catch { }
        }
    }

    private static (int ExitCode, string Output) Schtasks(string args)
    {
        var psi = new ProcessStartInfo("schtasks.exe", args)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit(15000);
        return (p.ExitCode, output);
    }

    // ---------- Atalho no Menu Iniciar ----------

    private static string StartMenuShortcut => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Claude Consumo.lnk");

    /// <summary>Cria/atualiza o atalho "Claude Consumo" no Menu Iniciar (para abrir pela busca do Windows).</summary>
    public static void EnsureStartMenuShortcut()
    {
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null) return;
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic lnk = shell.CreateShortcut(StartMenuShortcut);
            if (File.Exists(StartMenuShortcut) && string.Equals((string)lnk.TargetPath, ExePath, StringComparison.OrdinalIgnoreCase))
                return;
            lnk.TargetPath = ExePath;
            lnk.WorkingDirectory = Path.GetDirectoryName(ExePath);
            lnk.Description = "Widget de consumo do Claude na barra de tarefas";
            lnk.IconLocation = ExePath + ",0";
            lnk.Save();
        }
        catch { /* melhor esforço */ }
    }
}
