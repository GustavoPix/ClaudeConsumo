using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace ClaudeConsumo;

public sealed record UsageWindow(double Utilization, DateTimeOffset? ResetsAt);

/// <param name="Source">"API" (consulta do widget) ou "Claude Code" (cache gravado pelo próprio Claude Code).</param>
public sealed record UsageSnapshot(UsageWindow FiveHour, UsageWindow SevenDay, DateTimeOffset FetchedAt, string Source = "API");

public sealed class UsageException(string message, bool authProblem = false, TimeSpan? retryAfter = null) : Exception(message)
{
    public bool AuthProblem { get; } = authProblem;
    /// <summary>Preenchido em respostas 429: quanto esperar antes de consultar de novo.</summary>
    public TimeSpan? RetryAfter { get; } = retryAfter;
    public bool RateLimited => RetryAfter is not null;
}

/// <summary>
/// Lê o token OAuth que o Claude Code guarda em ~/.claude/.credentials.json e consulta
/// o mesmo endpoint usado pelo comando /usage. O token nunca é renovado nem gravado por
/// este app: quando expira, o próprio Claude Code o renova ao ser usado.
/// </summary>
public sealed class UsageService : IDisposable
{
    private const string UsageUrl = "https://api.anthropic.com/api/oauth/usage";
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };

    public static string CredentialsPath => Path.Combine(ClaudePaths.ConfigDir, ".credentials.json");

    private static string ReadAccessToken()
    {
        var path = CredentialsPath;
        if (!File.Exists(path))
            throw new UsageException("Credenciais do Claude Code não encontradas.\nFaça login com `claude` no terminal.", true);

        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var doc = JsonDocument.Parse(fs);
        if (!doc.RootElement.TryGetProperty("claudeAiOauth", out var oauth) ||
            !oauth.TryGetProperty("accessToken", out var tokenEl) ||
            tokenEl.GetString() is not { Length: > 0 } token)
            throw new UsageException("Nenhum login do Claude encontrado nas credenciais.", true);

        if (oauth.TryGetProperty("expiresAt", out var exp) && exp.ValueKind == JsonValueKind.Number &&
            DateTimeOffset.FromUnixTimeMilliseconds(exp.GetInt64()) < DateTimeOffset.UtcNow)
            throw new UsageException("Token do Claude Code expirado.\nUse o Claude Code para renová-lo.", true);

        return token;
    }

    private DateTimeOffset _lastRenew = DateTimeOffset.MinValue;

    public async Task<UsageSnapshot> FetchAsync(CancellationToken ct = default)
    {
        try
        {
            return await FetchOnceAsync(ct);
        }
        catch (UsageException ex) when (ex.AuthProblem && DateTimeOffset.Now - _lastRenew > TimeSpan.FromMinutes(5))
        {
            // Pede ao próprio Claude Code para renovar o login (ele grava o novo token no arquivo).
            _lastRenew = DateTimeOffset.Now;
            if (!await RenewViaClaudeCliAsync(ct)) throw;
            return await FetchOnceAsync(ct);
        }
    }

    private static string? FindClaudeCli()
    {
        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "claude.exe");
        if (File.Exists(local)) return local;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            foreach (var name in new[] { "claude.exe", "claude.cmd" })
            {
                try
                {
                    var p = Path.Combine(dir.Trim(), name);
                    if (File.Exists(p)) return p;
                }
                catch { /* entrada inválida no PATH */ }
            }
        }
        return null;
    }

    /// <summary>Executa `claude auth status`, que renova o token OAuth expirado sem consumir uso.</summary>
    private static async Task<bool> RenewViaClaudeCliAsync(CancellationToken ct)
    {
        var cli = FindClaudeCli();
        if (cli is null) return false;
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo(cli, "auth status")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = System.Diagnostics.Process.Start(psi);
            if (p is null) return false;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            _ = p.StandardOutput.ReadToEndAsync(timeout.Token);
            _ = p.StandardError.ReadToEndAsync(timeout.Token);
            await p.WaitForExitAsync(timeout.Token);
            return p.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Diagnóstico opcional (CLAUDECONSUMO_DEBUG=1): status, cabeçalhos e corpo das respostas de erro.</summary>
    public static Action<string>? Log { get; set; }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    private async Task<UsageSnapshot> FetchOnceAsync(CancellationToken ct)
    {
        var token = ReadAccessToken();

        using var req = new HttpRequestMessage(HttpMethod.Get, UsageUrl);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Headers.Add("anthropic-beta", "oauth-2025-04-20");
        req.Headers.UserAgent.ParseAdd("ClaudeConsumo/1.0");
        req.Headers.Accept.ParseAdd("application/json");

        HttpResponseMessage resp;
        try
        {
            resp = await _http.SendAsync(req, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new UsageException("Sem conexão com a API do Claude.");
        }

        using (resp)
        {
            if (Log is { } log)
            {
                var headers = string.Join("; ", resp.Headers.Concat(resp.Content.Headers)
                    .Where(h => !h.Key.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase))
                    .Select(h => $"{h.Key}={string.Join(",", h.Value)}"));
                var body = resp.IsSuccessStatusCode ? "" : " body=" + Truncate(await resp.Content.ReadAsStringAsync(ct), 400);
                log($"GET usage -> {(int)resp.StatusCode} {headers}{body}");
            }

            if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new UsageException("Token recusado (401).\nUse o Claude Code para renovar o login.", true);
            if (resp.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var ra = resp.Headers.RetryAfter;
                TimeSpan wait = ra?.Delta
                    ?? (ra?.Date is { } d ? d - DateTimeOffset.UtcNow : TimeSpan.Zero);
                throw new UsageException("Limite de consultas da API atingido (429).", retryAfter: wait < TimeSpan.Zero ? TimeSpan.Zero : wait);
            }
            if (!resp.IsSuccessStatusCode)
                throw new UsageException($"Erro da API: {(int)resp.StatusCode}.");

            var json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            return new UsageSnapshot(ParseWindow(root, "five_hour"), ParseWindow(root, "seven_day"), DateTimeOffset.Now);
        }
    }

    internal static UsageWindow ParseWindow(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var w) || w.ValueKind != JsonValueKind.Object)
            return new UsageWindow(0, null);

        double util = 0;
        if (w.TryGetProperty("utilization", out var u) && u.ValueKind == JsonValueKind.Number)
            util = u.GetDouble();

        DateTimeOffset? reset = null;
        if (w.TryGetProperty("resets_at", out var r) && r.ValueKind == JsonValueKind.String &&
            DateTimeOffset.TryParse(r.GetString(), out var parsed))
            reset = parsed.ToLocalTime();

        return new UsageWindow(util, reset);
    }

    public void Dispose() => _http.Dispose();
}
