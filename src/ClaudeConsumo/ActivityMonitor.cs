using System.IO;
using System.Text;
using System.Text.Json;

namespace ClaudeConsumo;

public enum ClawdState { Sleeping, Idle, Working, Waiting }

public sealed record ActivityStatus(ClawdState State, DateTime? LastActivityUtc, string? Project);

/// <summary>
/// Descobre o que o Claude Code está fazendo lendo os transcripts em ~/.claude/projects
/// (um .jsonl por sessão, atualizado a cada mensagem) e os avisos gravados pelo hook
/// de Notification (pedidos de permissão), ver <see cref="HookBridge"/>.
/// </summary>
public sealed class ActivityMonitor
{
    /// <summary>Até 1 min após a última atividade o Clawd continua "trabalhando".</summary>
    public static readonly TimeSpan WorkingGrace = TimeSpan.FromMinutes(1);
    /// <summary>De 1 a 30 min parado; depois disso, dormindo.</summary>
    public static readonly TimeSpan SleepAfter = TimeSpan.FromMinutes(30);
    /// <summary>Uma ferramenta "rodando" sem nenhuma escrita por mais que isso é considerada abandonada.</summary>
    private static readonly TimeSpan ToolStale = TimeSpan.FromMinutes(10);
    /// <summary>O modelo "gerando" sem escrever nada por mais que isso é considerado encerrado.</summary>
    private static readonly TimeSpan GeneratingStale = TimeSpan.FromMinutes(3);

    /// <summary>Ferramentas que sempre esperam uma resposta do usuário.</summary>
    private static readonly HashSet<string> AskTools = ["AskUserQuestion", "ExitPlanMode"];

    private enum SessionKind { Done, Generating, ToolRunning, Waiting }

    private sealed record SessionInfo(SessionKind Kind, string? Cwd);

    // cache: só relê o fim do arquivo quando ele muda
    private readonly Dictionary<string, (DateTime Mtime, SessionInfo Info)> _cache = new(StringComparer.OrdinalIgnoreCase);

    public static string ProjectsDir => Path.Combine(ClaudePaths.ConfigDir, "projects");

    public ActivityStatus Evaluate()
    {
        var now = DateTime.UtcNow;
        DateTime? last = null;
        bool busy = false;
        string? waitingProject = null;
        string? busyProject = null;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (Directory.Exists(ProjectsDir))
        {
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(ProjectsDir, "*.jsonl", SearchOption.AllDirectories).ToList(); }
            catch { files = []; }

            foreach (var file in files)
            {
                DateTime mtime;
                try { mtime = File.GetLastWriteTimeUtc(file); } catch { continue; }
                if (last is null || mtime > last) last = mtime;

                var age = now - mtime;
                if (age > SleepAfter) continue;
                seen.Add(file);

                if (!_cache.TryGetValue(file, out var c) || c.Mtime != mtime)
                {
                    c = (mtime, ReadSession(file));
                    _cache[file] = c;
                }

                // Transcripts de subagentes (agent-*.jsonl, pasta subagents) só contam como atividade
                // recente: terminam com o tool_result do "handback", que não significa trabalho em
                // andamento. Enquanto um subagente roda, a sessão principal fica com a ferramenta
                // Agent/Task pendente e já conta como trabalhando.
                if (IsSubagent(file)) continue;

                switch (c.Info.Kind)
                {
                    case SessionKind.Waiting:
                        waitingProject ??= ProjectName(c.Info.Cwd);
                        break;
                    case SessionKind.ToolRunning when age < ToolStale:
                    case SessionKind.Generating when age < GeneratingStale:
                        busy = true;
                        busyProject ??= ProjectName(c.Info.Cwd);
                        break;
                }
            }
        }

        foreach (var key in _cache.Keys.Where(k => !seen.Contains(k)).ToList()) _cache.Remove(key);

        // Pedidos de permissão avisados pelo hook
        foreach (var flag in HookBridge.ReadWaitingFlags())
        {
            if (now - flag.TimeUtc > SleepAfter) { HookBridge.Delete(flag); continue; }
            if (flag.TranscriptPath is { } tp && File.Exists(tp) &&
                File.GetLastWriteTimeUtc(tp) > flag.TimeUtc.AddSeconds(2))
            {
                // o usuário respondeu e a sessão seguiu em frente
                HookBridge.Delete(flag);
                continue;
            }
            waitingProject ??= ProjectName(flag.Cwd) ?? "Claude Code";
        }

        if (waitingProject is not null) return new ActivityStatus(ClawdState.Waiting, last, waitingProject);
        if (busy) return new ActivityStatus(ClawdState.Working, last, busyProject);
        if (last is { } l)
        {
            var idle = now - l;
            if (idle < WorkingGrace) return new ActivityStatus(ClawdState.Working, last, null);
            if (idle < SleepAfter) return new ActivityStatus(ClawdState.Idle, last, null);
        }
        return new ActivityStatus(ClawdState.Sleeping, last, null);
    }

    private static bool IsSubagent(string file) =>
        Path.GetFileName(file).StartsWith("agent-", StringComparison.OrdinalIgnoreCase) ||
        file.Contains(Path.DirectorySeparatorChar + "subagents" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static string? ProjectName(string? cwd) =>
        string.IsNullOrWhiteSpace(cwd) ? null : Path.GetFileName(cwd.TrimEnd('\\', '/'));

    /// <summary>Lê o fim do transcript e classifica pela última mensagem.</summary>
    private static SessionInfo ReadSession(string file)
    {
        try
        {
            const int TailBytes = 256 * 1024;
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long start = Math.Max(0, fs.Length - TailBytes);
            fs.Seek(start, SeekOrigin.Begin);
            using var reader = new StreamReader(fs, Encoding.UTF8);
            var text = reader.ReadToEnd();
            var lines = text.Split('\n');
            int first = start > 0 ? 1 : 0; // primeira linha pode estar cortada

            for (int i = lines.Length - 1; i >= first; i--)
            {
                var line = lines[i].Trim();
                if (line.Length == 0) continue;
                JsonDocument doc;
                try { doc = JsonDocument.Parse(line); } catch { continue; }
                using (doc)
                {
                    var root = doc.RootElement;
                    var type = root.TryGetProperty("type", out var t) ? t.GetString() : null;
                    if (type is not ("user" or "assistant")) continue;
                    if (root.TryGetProperty("isMeta", out var meta) && meta.ValueKind == JsonValueKind.True) continue;
                    var cwd = root.TryGetProperty("cwd", out var cw) ? cw.GetString() : null;
                    if (!root.TryGetProperty("message", out var msg)) continue;
                    return new SessionInfo(Classify(type, msg), cwd);
                }
            }
        }
        catch { /* arquivo em uso ou ilegível */ }
        return new SessionInfo(SessionKind.Done, null);
    }

    private static SessionKind Classify(string type, JsonElement msg)
    {
        msg.TryGetProperty("content", out var content);

        if (type == "user")
        {
            // "[Request interrupted by user]" encerra o turno
            if (FirstText(content) is { } txt && txt.StartsWith("[Request interrupted", StringComparison.Ordinal))
                return SessionKind.Done;
            return SessionKind.Generating; // prompt ou resultado de ferramenta: o modelo está gerando
        }

        if (content.ValueKind == JsonValueKind.Array)
        {
            bool anyTool = false;
            foreach (var block in content.EnumerateArray())
            {
                if (block.TryGetProperty("type", out var bt) && bt.GetString() == "tool_use")
                {
                    anyTool = true;
                    var name = block.TryGetProperty("name", out var n) ? n.GetString() : null;
                    if (name is not null && AskTools.Contains(name)) return SessionKind.Waiting;
                }
            }
            if (anyTool) return SessionKind.ToolRunning; // ou aguardando permissão: ver hook
        }

        var stop = msg.TryGetProperty("stop_reason", out var sr) && sr.ValueKind == JsonValueKind.String ? sr.GetString() : null;
        return stop is "end_turn" or "stop_sequence" or "max_tokens" or "refusal" ? SessionKind.Done : SessionKind.Generating;
    }

    private static string? FirstText(JsonElement content)
    {
        if (content.ValueKind == JsonValueKind.String) return content.GetString();
        if (content.ValueKind != JsonValueKind.Array) return null;
        foreach (var b in content.EnumerateArray())
            if (b.TryGetProperty("type", out var t) && t.GetString() == "text" && b.TryGetProperty("text", out var tx))
                return tx.GetString();
        return null;
    }
}
