using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ClaudeConsumo;

public static class ClaudePaths
{
    public static string ConfigDir
    {
        get
        {
            var dir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
            return string.IsNullOrWhiteSpace(dir)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude")
                : dir;
        }
    }

    public static string SettingsFile => Path.Combine(ConfigDir, "settings.json");
}

public sealed record WaitingFlag(string File, string? SessionId, string? TranscriptPath, string? Cwd, DateTime TimeUtc);

/// <summary>
/// Ponte com os hooks do Claude Code. O Claude Code não grava no transcript que está
/// esperando uma permissão, mas dispara o evento Notification (permission_prompt).
/// O hook executa "ClaudeConsumo.exe --hook", que só grava um arquivo de aviso em
/// %LOCALAPPDATA%\ClaudeConsumo\waiting e termina — o widget lê esses arquivos.
/// </summary>
public static class HookBridge
{
    private const string Matcher = "permission_prompt|elicitation_dialog";
    private const string Marker = "--hook";

    public static string WaitingDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClaudeConsumo", "waiting");

    // ---------- Executado pelo Claude Code ----------

    /// <summary>Recebe o JSON do hook pela entrada padrão. Nunca falha (sempre retorna 0).</summary>
    public static int HandleHook()
    {
        try
        {
            using var stdin = Console.OpenStandardInput();
            using var doc = JsonDocument.Parse(stdin);
            var root = doc.RootElement;
            string? Get(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

            var kind = Get("notification_type");
            if (kind is not null && kind is not ("permission_prompt" or "elicitation_dialog")) return 0;

            var session = Get("session_id") ?? Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(WaitingDir);
            var payload = new JsonObject
            {
                ["session_id"] = session,
                ["transcript_path"] = Get("transcript_path"),
                ["cwd"] = Get("cwd"),
                ["type"] = kind,
                ["time"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            };
            var safe = string.Concat(session.Where(char.IsLetterOrDigit).Take(64));
            File.WriteAllText(Path.Combine(WaitingDir, safe + ".json"), payload.ToJsonString());
        }
        catch { /* um hook nunca deve atrapalhar o Claude Code */ }
        return 0;
    }

    // ---------- Lido pelo widget ----------

    public static IEnumerable<WaitingFlag> ReadWaitingFlags()
    {
        if (!Directory.Exists(WaitingDir)) yield break;
        string[] files;
        try { files = Directory.GetFiles(WaitingDir, "*.json"); } catch { yield break; }
        foreach (var f in files)
        {
            WaitingFlag? flag = null;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(f));
                var r = doc.RootElement;
                string? Get(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                var ms = r.TryGetProperty("time", out var t) && t.ValueKind == JsonValueKind.Number ? t.GetInt64() : 0;
                flag = new WaitingFlag(f, Get("session_id"), Get("transcript_path"), Get("cwd"),
                    DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime);
            }
            catch { /* arquivo sendo escrito; tenta na próxima */ }
            if (flag is not null) yield return flag;
        }
    }

    public static void Delete(WaitingFlag flag)
    {
        try { File.Delete(flag.File); } catch { }
    }

    // ---------- Instalação do hook em ~/.claude/settings.json ----------

    private static string HookCommand => $"\"{(Environment.ProcessPath ?? "ClaudeConsumo.exe").Replace('\\', '/')}\" {Marker}";

    private static bool IsOurs(JsonNode? hook) =>
        hook?["command"]?.GetValue<string>() is { } cmd &&
        cmd.Contains("ClaudeConsumo", StringComparison.OrdinalIgnoreCase) && cmd.Contains(Marker);

    public static bool IsInstalled()
    {
        try
        {
            var root = LoadSettings();
            return root?["hooks"]?["Notification"] is JsonArray arr &&
                   arr.Any(g => g?["hooks"] is JsonArray hs && hs.Any(IsOurs));
        }
        catch { return false; }
    }

    public static void Install() => Update(install: true);

    public static void Uninstall() => Update(install: false);

    private static JsonObject? LoadSettings()
    {
        var path = ClaudePaths.SettingsFile;
        if (!File.Exists(path)) return null;
        var text = File.ReadAllText(path);
        if (string.IsNullOrWhiteSpace(text)) return new JsonObject();
        return JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
               ?? throw new InvalidDataException("settings.json não é um objeto JSON.");
    }

    private static void Update(bool install)
    {
        var path = ClaudePaths.SettingsFile;
        var root = LoadSettings() ?? new JsonObject();

        var hooks = root["hooks"] as JsonObject;
        if (hooks is null)
        {
            if (!install) return;
            hooks = new JsonObject();
            root["hooks"] = hooks;
        }
        var notif = hooks["Notification"] as JsonArray;
        if (notif is null)
        {
            if (!install) return;
            notif = new JsonArray();
            hooks["Notification"] = notif;
        }

        // remove versões anteriores do nosso hook
        foreach (var group in notif.OfType<JsonObject>().ToList())
        {
            if (group["hooks"] is not JsonArray hs) continue;
            foreach (var h in hs.Where(IsOurs).ToList()) hs.Remove(h);
            if (hs.Count == 0) notif.Remove(group);
        }

        if (install)
        {
            notif.Add(new JsonObject
            {
                ["matcher"] = Matcher,
                ["hooks"] = new JsonArray(new JsonObject
                {
                    ["type"] = "command",
                    ["command"] = HookCommand,
                    ["timeout"] = 10,
                }),
            });
        }
        else
        {
            if (notif.Count == 0) hooks.Remove("Notification");
            if (hooks.Count == 0) root.Remove("hooks");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (File.Exists(path))
        {
            var backup = path + ".claudeconsumo.bak";
            if (!File.Exists(backup)) File.Copy(path, backup);
        }
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, path, overwrite: true);
    }
}
