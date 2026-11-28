using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ClaudeConsumo;

/// <summary>
/// Fontes de dados que não gastam consultas da API:
/// <list type="bullet">
/// <item>o estado do próprio widget, salvo em disco (reiniciar não gera consulta extra);</item>
/// <item>o cache <c>cachedUsageUtilization</c> que o Claude Code grava em <c>~/.claude.json</c>
/// sempre que ele mesmo consulta o uso.</item>
/// </list>
/// </summary>
public static class UsageCache
{
    private static string StateFile =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClaudeConsumo", "state.json");

    /// <summary>~/.claude.json (ou dentro de CLAUDE_CONFIG_DIR, quando definido).</summary>
    private static string ClaudeJson
    {
        get
        {
            var dir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
            return string.IsNullOrWhiteSpace(dir)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude.json")
                : Path.Combine(dir, ".claude.json");
        }
    }

    // ---------- Cache do Claude Code ----------

    private static DateTime _claudeJsonMtime;
    private static UsageSnapshot? _claudeJsonSnapshot;

    /// <summary>Último uso que o Claude Code consultou. Só relê o arquivo quando ele muda.</summary>
    public static UsageSnapshot? ReadClaudeCodeCache()
    {
        try
        {
            var path = ClaudeJson;
            if (!File.Exists(path)) return null;
            var mtime = File.GetLastWriteTimeUtc(path);
            if (mtime == _claudeJsonMtime) return _claudeJsonSnapshot;
            _claudeJsonMtime = mtime;

            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var doc = JsonDocument.Parse(fs);
            if (!doc.RootElement.TryGetProperty("cachedUsageUtilization", out var cache) ||
                !cache.TryGetProperty("utilization", out var util) ||
                !cache.TryGetProperty("fetchedAtMs", out var at) || at.ValueKind != JsonValueKind.Number)
                return _claudeJsonSnapshot = null;

            _claudeJsonSnapshot = new UsageSnapshot(
                UsageService.ParseWindow(util, "five_hour"),
                UsageService.ParseWindow(util, "seven_day"),
                DateTimeOffset.FromUnixTimeMilliseconds(at.GetInt64()).ToLocalTime(),
                "Claude Code");
            return _claudeJsonSnapshot;
        }
        catch
        {
            return null; // arquivo sendo reescrito pelo Claude Code; tenta na próxima
        }
    }

    // ---------- Estado do widget ----------

    public sealed record State(UsageSnapshot? Snapshot, DateTimeOffset NextPoll, TimeSpan Backoff);

    public static State? Load()
    {
        try
        {
            if (!File.Exists(StateFile)) return null;
            var o = JsonNode.Parse(File.ReadAllText(StateFile)) as JsonObject;
            if (o is null) return null;

            UsageSnapshot? snap = null;
            if (o["snapshot"] is JsonObject s)
            {
                snap = new UsageSnapshot(
                    ReadWindow(s["five_hour"]), ReadWindow(s["seven_day"]),
                    DateTimeOffset.Parse(s["fetched_at"]!.GetValue<string>()),
                    s["source"]?.GetValue<string>() ?? "API");
            }
            var next = o["next_poll"]?.GetValue<string>() is { } n ? DateTimeOffset.Parse(n) : DateTimeOffset.MinValue;
            var backoff = TimeSpan.FromSeconds(o["backoff_s"]?.GetValue<double>() ?? 0);
            return new State(snap, next, backoff);
        }
        catch
        {
            return null;
        }
    }

    public static void Save(State state)
    {
        try
        {
            var o = new JsonObject
            {
                ["next_poll"] = state.NextPoll.ToString("O"),
                ["backoff_s"] = state.Backoff.TotalSeconds,
            };
            if (state.Snapshot is { } s)
            {
                o["snapshot"] = new JsonObject
                {
                    ["five_hour"] = WriteWindow(s.FiveHour),
                    ["seven_day"] = WriteWindow(s.SevenDay),
                    ["fetched_at"] = s.FetchedAt.ToString("O"),
                    ["source"] = s.Source,
                };
            }
            Directory.CreateDirectory(Path.GetDirectoryName(StateFile)!);
            File.WriteAllText(StateFile, o.ToJsonString());
        }
        catch { /* estado é só uma otimização */ }
    }

    private static JsonObject WriteWindow(UsageWindow w) => new()
    {
        ["utilization"] = w.Utilization,
        ["resets_at"] = w.ResetsAt?.ToString("O"),
    };

    private static UsageWindow ReadWindow(JsonNode? n) => new(
        n?["utilization"]?.GetValue<double>() ?? 0,
        n?["resets_at"]?.GetValue<string>() is { } r ? DateTimeOffset.Parse(r) : null);
}
