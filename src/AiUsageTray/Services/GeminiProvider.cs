using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AiUsageTray.Models;

namespace AiUsageTray.Services;

/// <summary>
/// Gemini CLI의 OAuth 자격증명(~/.gemini/oauth_creds.json)을 읽어
/// Google Code Assist 사용량 엔드포인트에서 모델별 잔여 한도와 리셋 시각을 조회한다.
/// 기본은 읽기 전용이며, 자동 갱신 옵션이 켜져 있을 때만 만료된 토큰을 갱신해 되쓴다.
/// </summary>
public sealed class GeminiProvider : IUsageProvider
{
    private const string LoadCodeAssistUrl = "https://cloudcode-pa.googleapis.com/v1internal:loadCodeAssist";
    private const string RetrieveQuotaUrl = "https://cloudcode-pa.googleapis.com/v1internal:retrieveUserQuota";
    private const string TokenUrl = "https://oauth2.googleapis.com/token";

    private static readonly TimeSpan RefreshRetryDelay = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan DefaultBackoff = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(30);

    private static readonly Regex ClientIdRegex = new(
        @"OAUTH_CLIENT_ID\s*=\s*""([^""]+)""",
        RegexOptions.Compiled);

    private static readonly Regex ClientSecretRegex = new(
        @"OAUTH_CLIENT_SECRET\s*=\s*""([^""]+)""",
        RegexOptions.Compiled);

    private readonly HttpClient _http;
    private readonly Func<string> _credentialsPath;
    private readonly Func<bool> _autoRefresh;

    // 조회가 겹쳐도 토큰 갱신은 한 번만 수행한다.
    private readonly SemaphoreSlim _refreshGate = new(1, 1);

    private static string BackoffFile =>
        Path.Combine(AppSettings.SettingsDirectory, "gemini-usage-backoff.json");

    private DateTime _blockedUntil = DateTime.MinValue;
    private string? _rejectedRefreshToken;
    private DateTime _refreshBlockedUntil = DateTime.MinValue;

    // loadCodeAssist 응답(프로젝트 ID·요금제)을 캐시해 매 주기마다 왕복을 절반으로 줄인다.
    private string? _cachedTokenKey;
    private string? _cachedProjectId;
    private string _cachedPlan = "";

    // 설치된 Gemini CLI 패키지에서 동적으로 읽은 OAuth 클라이언트 정보 캐시.
    private (string ClientId, string ClientSecret)? _cachedOAuthClient;
    private bool _oauthClientSearched;

    public string Name => "Gemini";

    /// <summary>로컬에 agy CLI가 설치되어 있는지 확인한다.</summary>
    public static bool IsCliAvailable() => FindAgyExecutable() is not null;

    /// <summary>지정된 경로에 유효한 형식의 Gemini OAuth 토큰이 들어 있는지 확인한다.</summary>
    public static bool HasToken(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            return ReadString(root, "access_token").Length > 0 ||
                   ReadString(root, "refresh_token").Length > 0;
        }
        catch
        {
            return false;
        }
    }

    public GeminiProvider(HttpClient http, Func<string> credentialsPath, Func<bool> autoRefresh)
    {
        _http = http;
        _credentialsPath = credentialsPath;
        _autoRefresh = autoRefresh;
        _blockedUntil = LoadBlockedUntil();
    }

    public async Task<ProviderUsage> FetchAsync(CancellationToken ct)
    {
        // 1순위: 공식 agy CLI의 `agy usage --json` (5시간 세션 + 주간 한도, 토큰 소모 없음).
        var cliResult = await TryFetchFromAgyCliAsync(ct).ConfigureAwait(false);
        if (cliResult is not null)
            return cliResult;

        // 2순위: GCP Standard/Enterprise용 ~/.gemini/oauth_creds.json 폴백.
        string path = _credentialsPath();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return ProviderUsage.SignedOut(Name);

        var creds = await ReadCredentialsAsync(path, ct).ConfigureAwait(false);
        if (creds is null)
            return ProviderUsage.Unavailable(Name, Strings.Get("error.credentialsUnreadable", ""));

        if (creds.AccessToken.Length == 0 && creds.RefreshToken.Length == 0)
            return ProviderUsage.SignedOut(Name);

        if (DateTime.Now < _blockedUntil)
        {
            int wait = (int)Math.Ceiling((_blockedUntil - DateTime.Now).TotalSeconds);
            return ProviderUsage.Unavailable(Name, Strings.Get("error.rateLimitedWait", wait));
        }

        string token = creds.AccessToken;
        if (creds.Expired)
        {
            if (!_autoRefresh() || creds.RefreshToken.Length == 0)
                return ProviderUsage.Unavailable(Name, Strings.Get("error.tokenRefresh"));

            string? refreshed = await RefreshOAuthAsync(path, creds, ct).ConfigureAwait(false);
            if (string.IsNullOrEmpty(refreshed))
                return ProviderUsage.Unavailable(Name, Strings.Get("error.tokenRefresh"));

            token = refreshed;
        }

        return await FetchWithTokenAsync(path, creds, token, allowRetryOn401: true, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// `agy usage --json`을 실행해 Gemini 모델군의 5시간 세션과 주간 한도를 읽는다.
    /// agy가 설치되지 않았거나 조회할 수 없으면 null을 돌려 OAuth 경로로 폴백한다.
    /// </summary>
    private async Task<ProviderUsage?> TryFetchFromAgyCliAsync(CancellationToken ct)
    {
        string? agyPath = FindAgyExecutable();
        if (agyPath is null) return null;

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = agyPath,
                Arguments = "usage --json",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };

            using var proc = Process.Start(psi);
            if (proc is null) return null;

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(20));

            Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            Task<string> stderrTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);

            try
            {
                await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                if (ct.IsCancellationRequested) throw;
                return null;
            }

            string stdout = await stdoutTask.ConfigureAwait(false);
            _ = await stderrTask.ConfigureAwait(false);

            if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout))
                return null;

            return ParseAgyUsageJson(stdout);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private ProviderUsage? ParseAgyUsageJson(string stdout)
    {
        int start = stdout.IndexOf('{');
        int end = stdout.LastIndexOf('}');
        if (start < 0 || end <= start) return null;

        using var doc = JsonDocument.Parse(stdout[start..(end + 1)]);
        var root = doc.RootElement;

        if (!string.Equals(ReadString(root, "status"), "SUCCESS", StringComparison.OrdinalIgnoreCase))
            return null;

        if (!root.TryGetProperty("command", out var cmd) || cmd.ValueKind != JsonValueKind.Object ||
            !cmd.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object ||
            !data.TryGetProperty("groups", out var groups) || groups.ValueKind != JsonValueKind.Array)
            return null;

        JsonElement? targetGroup = null;
        JsonElement? firstGroup = null;
        foreach (var group in groups.EnumerateArray())
        {
            if (group.ValueKind != JsonValueKind.Object) continue;
            firstGroup ??= group;
            string groupName = ReadString(group, "name");
            if (groupName.Contains("gemini", StringComparison.OrdinalIgnoreCase))
            {
                targetGroup = group;
                break;
            }
        }

        var chosen = targetGroup ?? firstGroup;
        if (chosen is null ||
            !chosen.Value.TryGetProperty("buckets", out var buckets) ||
            buckets.ValueKind != JsonValueKind.Array)
            return null;

        var windows = new List<UsageWindow>();
        foreach (var bucket in buckets.EnumerateArray())
        {
            if (bucket.ValueKind != JsonValueKind.Object) continue;

            if (!bucket.TryGetProperty("remaining_fraction", out var rfEl) ||
                rfEl.ValueKind != JsonValueKind.Number ||
                !rfEl.TryGetDouble(out double remainingFraction) ||
                !double.IsFinite(remainingFraction))
                continue;

            remainingFraction = Math.Clamp(remainingFraction, 0.0, 1.0);
            string windowType = ReadString(bucket, "window").ToLowerInvariant();
            string bucketId = ReadString(bucket, "id").ToLowerInvariant();
            string bucketName = ReadString(bucket, "name");

            WindowKind kind = windowType == "5h" || bucketId.EndsWith("-5h", StringComparison.Ordinal)
                ? WindowKind.Session
                : windowType == "weekly" || bucketId.EndsWith("-weekly", StringComparison.Ordinal)
                    ? WindowKind.Weekly
                    : WindowKind.Other;

            windows.Add(new UsageWindow
            {
                Kind = kind,
                RawLabel = kind == WindowKind.Other ? bucketName : "",
                Percent = Math.Clamp((1.0 - remainingFraction) * 100.0, 0.0, 100.0),
                ResetsAt = ReadResetTime(bucket, "reset_time"),
            });
        }

        if (windows.Count == 0) return null;

        // 위젯바와 카드의 위/아래 순서(세션 -> 주간 -> 기타)를 일관되게 맞춘다.
        var ordered = windows
            .OrderBy(w => w.Kind switch
            {
                WindowKind.Session => 0,
                WindowKind.Weekly => 1,
                _ => 2,
            })
            .ToList();

        return new ProviderUsage
        {
            Provider = Name,
            PlanName = "",
            Windows = ordered,
            LastUpdated = DateTime.Now,
        };
    }

    private static string? FindAgyExecutable()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(localAppData))
        {
            string standard = Path.Combine(localAppData, "agy", "bin", "agy.exe");
            if (File.Exists(standard)) return standard;
        }

        string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (string entry in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string dir = entry.Trim().Trim('"');
            if (dir.Length == 0) continue;

            foreach (string name in new[] { "agy.exe", "agy.cmd" })
            {
                try
                {
                    string candidate = Path.Combine(dir, name);
                    if (File.Exists(candidate)) return candidate;
                }
                catch { }
            }
        }

        return null;
    }

    private async Task<ProviderUsage> FetchWithTokenAsync(
        string path,
        GeminiCreds creds,
        string token,
        bool allowRetryOn401,
        CancellationToken ct)
    {
        try
        {
            var projectInfo = await EnsureProjectInfoAsync(token, ct).ConfigureAwait(false);
            if (projectInfo.Unauthorized)
            {
                if (allowRetryOn401 && _autoRefresh() && creds.RefreshToken.Length > 0)
                {
                    string? refreshed = await RefreshOAuthAsync(path, creds, ct, force: true).ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(refreshed))
                        return await FetchWithTokenAsync(path, creds, refreshed, allowRetryOn401: false, ct)
                            .ConfigureAwait(false);
                }

                return ProviderUsage.Unavailable(Name, Strings.Get("error.tokenRefresh"));
            }

            if (projectInfo.RateLimited is { } rlRetry)
                return ProviderUsage.Unavailable(Name, Strings.Get("error.rateLimited", (int)rlRetry.TotalSeconds));

            if (projectInfo.Error is not null)
                return ProviderUsage.Unavailable(Name, projectInfo.Error);

            if (string.IsNullOrEmpty(projectInfo.ProjectId))
                return ProviderUsage.Unavailable(Name, Strings.Get("error.geminiProjectMissing"));

            string bodyJson = JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["project"] = projectInfo.ProjectId,
            });

            using var req = NewAuthorizedPost(RetrieveQuotaUrl, token, bodyJson);
            using var res = await _http.SendAsync(req, ct).ConfigureAwait(false);

            if (res.StatusCode == HttpStatusCode.Unauthorized)
            {
                InvalidateProjectCache();
                if (allowRetryOn401 && _autoRefresh() && creds.RefreshToken.Length > 0)
                {
                    string? refreshed = await RefreshOAuthAsync(path, creds, ct, force: true).ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(refreshed))
                        return await FetchWithTokenAsync(path, creds, refreshed, allowRetryOn401: false, ct)
                            .ConfigureAwait(false);
                }

                return ProviderUsage.Unavailable(Name, Strings.Get("error.tokenRefresh"));
            }

            if ((int)res.StatusCode == 429)
            {
                TimeSpan retry = SetBackoff(res);
                return ProviderUsage.Unavailable(Name, Strings.Get("error.rateLimited", (int)retry.TotalSeconds));
            }

            if (!res.IsSuccessStatusCode)
                return ProviderUsage.Unavailable(Name, Strings.Get("error.httpFailed", (int)res.StatusCode));

            _blockedUntil = DateTime.MinValue;
            ClearBlockedUntil();

            string body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return ParseQuota(body, projectInfo.PlanName);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (HttpRequestException)
        {
            return ProviderUsage.Unavailable(Name, Strings.Get("error.network"));
        }
        catch (Exception ex)
        {
            return ProviderUsage.Unavailable(Name, ex.Message);
        }
    }

    private sealed record ProjectResult(
        string? ProjectId,
        string PlanName,
        bool Unauthorized = false,
        TimeSpan? RateLimited = null,
        string? Error = null);

    private async Task<ProjectResult> EnsureProjectInfoAsync(string token, CancellationToken ct)
    {
        string tokenKey = token.Length > 24 ? token[^24..] : token;
        if (_cachedTokenKey == tokenKey && !string.IsNullOrEmpty(_cachedProjectId))
            return new ProjectResult(_cachedProjectId, _cachedPlan);

        string? envProject = Environment.GetEnvironmentVariable("GOOGLE_CLOUD_PROJECT");
        if (string.IsNullOrWhiteSpace(envProject))
            envProject = Environment.GetEnvironmentVariable("GOOGLE_CLOUD_PROJECT_ID");

        var metadata = new Dictionary<string, object>
        {
            ["ideType"] = "IDE_UNSPECIFIED",
            ["platform"] = "PLATFORM_UNSPECIFIED",
            ["pluginType"] = "GEMINI",
        };
        if (!string.IsNullOrWhiteSpace(envProject))
            metadata["duetProject"] = envProject;

        var payload = new Dictionary<string, object>
        {
            ["metadata"] = metadata,
        };
        if (!string.IsNullOrWhiteSpace(envProject))
            payload["cloudaicompanionProject"] = envProject;

        using var req = NewAuthorizedPost(LoadCodeAssistUrl, token, JsonSerializer.Serialize(payload));
        using var res = await _http.SendAsync(req, ct).ConfigureAwait(false);

        if (res.StatusCode == HttpStatusCode.Unauthorized)
            return new ProjectResult(null, "", Unauthorized: true);

        if ((int)res.StatusCode == 429)
            return new ProjectResult(null, "", RateLimited: SetBackoff(res));

        if (!res.IsSuccessStatusCode)
            return new ProjectResult(null, "", Error: Strings.Get("error.httpFailed", (int)res.StatusCode));

        string body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        string? projectId = ReadString(root, "cloudaicompanionProject");
        if (string.IsNullOrWhiteSpace(projectId))
            projectId = envProject;

        string plan = ExtractPlanName(root);

        if (string.IsNullOrWhiteSpace(projectId))
        {
            string ineligible = ExtractIneligibleReason(root);
            if (ineligible.Length > 0)
                return new ProjectResult(null, plan, Error: ineligible);
        }

        if (!string.IsNullOrWhiteSpace(projectId))
        {
            _cachedTokenKey = tokenKey;
            _cachedProjectId = projectId;
            _cachedPlan = plan;
        }

        return new ProjectResult(projectId, plan);
    }

    private static string ExtractIneligibleReason(JsonElement root)
    {
        if (!root.TryGetProperty("ineligibleTiers", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return "";

        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            string code = ReadString(item, "reasonCode");
            string msg = ReadString(item, "reasonMessage");
            if (code == "UNSUPPORTED_CLIENT")
                return Strings.Get("error.geminiUnsupportedClient");
            if (msg.Length > 0)
                return msg;
        }

        return "";
    }

    private void InvalidateProjectCache()
    {
        _cachedTokenKey = null;
        _cachedProjectId = null;
        _cachedPlan = "";
    }

    private static string ExtractPlanName(JsonElement root)
    {
        if (root.TryGetProperty("paidTier", out var paid) && paid.ValueKind == JsonValueKind.Object)
        {
            string name = NormalizeTierName(ReadString(paid, "name"), ReadString(paid, "id"));
            if (name.Length > 0) return name;
        }

        if (root.TryGetProperty("currentTier", out var current) && current.ValueKind == JsonValueKind.Object)
        {
            string name = NormalizeTierName(ReadString(current, "name"), ReadString(current, "id"));
            if (name.Length > 0) return name;
        }

        return "";
    }

    private static string NormalizeTierName(string name, string id)
    {
        string raw = name.Length > 0 ? name : id;
        if (raw.Length == 0) return "";

        string lower = raw.ToLowerInvariant();
        if (lower.Contains("ultra")) return "Ultra";
        if (lower.Contains("pro") || lower.Contains("standard")) return "Pro";
        if (lower.Contains("free") || lower.Contains("legacy")) return "Free";
        return raw;
    }

    private ProviderUsage ParseQuota(string body, string planName)
    {
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        if (!root.TryGetProperty("buckets", out var buckets) || buckets.ValueKind != JsonValueKind.Array)
            return ProviderUsage.Unavailable(Name, Strings.Get("error.geminiNoQuota"));

        // 같은 모델군의 여러 별칭이 내려올 수 있어 표시 이름 기준으로 묶고 가장 낮은 잔여량을 취한다.
        var grouped = new Dictionary<string, (double RemainingFraction, DateTime? ResetAt, int Order)>(
            StringComparer.OrdinalIgnoreCase);

        foreach (var bucket in buckets.EnumerateArray())
        {
            if (bucket.ValueKind != JsonValueKind.Object) continue;

            string modelId = ReadString(bucket, "modelId");
            if (modelId.Length == 0) continue;

            if (!bucket.TryGetProperty("remainingFraction", out var rfEl) ||
                rfEl.ValueKind != JsonValueKind.Number ||
                !rfEl.TryGetDouble(out double remainingFraction) ||
                !double.IsFinite(remainingFraction))
                continue;

            remainingFraction = Math.Clamp(remainingFraction, 0.0, 1.0);
            DateTime? resetAt = ReadResetTime(bucket, "resetTime");

            var (label, order) = FormatModelLabel(modelId);
            if (!grouped.TryGetValue(label, out var existing) || remainingFraction < existing.RemainingFraction)
            {
                grouped[label] = (remainingFraction, resetAt ?? existing.ResetAt, order);
            }
        }

        if (grouped.Count == 0)
            return ProviderUsage.Unavailable(Name, Strings.Get("error.geminiNoQuota"));

        var windows = grouped
            .OrderBy(kv => kv.Value.Order)
            .ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => new UsageWindow
            {
                Kind = WindowKind.Other,
                RawLabel = kv.Key,
                Percent = Math.Clamp((1.0 - kv.Value.RemainingFraction) * 100.0, 0.0, 100.0),
                ResetsAt = kv.Value.ResetAt,
            })
            .ToList();

        return new ProviderUsage
        {
            Provider = Name,
            PlanName = planName,
            Windows = windows,
            LastUpdated = DateTime.Now,
        };
    }

    private static (string Label, int Order) FormatModelLabel(string modelId)
    {
        string clean = modelId.Trim();
        if (clean.StartsWith("models/", StringComparison.OrdinalIgnoreCase))
            clean = clean["models/".Length..];
        if (clean.StartsWith("gemini-", StringComparison.OrdinalIgnoreCase))
            clean = clean["gemini-".Length..];

        // -preview, -exp, 날짜 접미사를 정리해 카드와 위젯바에서 짧게 읽히도록 한다.
        clean = Regex.Replace(clean, @"-(preview|exp)(-\d{2}-\d{2})?$", "", RegexOptions.IgnoreCase);
        clean = Regex.Replace(clean, @"-\d{3}$", "");

        string[] parts = clean.Split('-', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length > 0 && char.IsLetter(parts[i][0]))
                parts[i] = char.ToUpperInvariant(parts[i][0]) + parts[i][1..];
        }

        string label = parts.Length > 0 ? string.Join(" ", parts) : modelId;
        string lower = label.ToLowerInvariant();
        int order = lower.Contains("pro") ? 0
            : lower.Contains("flash lite") ? 2
            : lower.Contains("flash") ? 1
            : 3;

        return (label, order);
    }

    private sealed record GeminiCreds(
        string AccessToken,
        string RefreshToken,
        long ExpiryDateMs,
        string ClientId,
        string ClientSecret)
    {
        public bool Expired =>
            AccessToken.Length == 0 ||
            (ExpiryDateMs > 0 && ExpiryDateMs <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 60_000);
    }

    private static async Task<GeminiCreds?> ReadCredentialsAsync(string path, CancellationToken ct)
    {
        try
        {
            string raw = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            string access = ReadString(root, "access_token");
            string refresh = ReadString(root, "refresh_token");
            long expiry = ReadLong(root, "expiry_date");
            string clientId = ReadString(root, "client_id");
            string clientSecret = ReadString(root, "client_secret");

            return new GeminiCreds(access, refresh, expiry, clientId, clientSecret);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// 만료된 OAuth 액세스 토큰을 갱신해 oauth_creds.json에 안전하게 되쓴다.
    /// 쓰기 직전에 파일을 다시 읽어 그사이 CLI가 먼저 갱신했으면 덮어쓰지 않는다.
    /// </summary>
    private async Task<string?> RefreshOAuthAsync(
        string path,
        GeminiCreds initial,
        CancellationToken ct,
        bool force = false)
    {
        await _refreshGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var before = await ReadCredentialsAsync(path, ct).ConfigureAwait(false);
            if (before is null || before.RefreshToken.Length == 0) return null;
            if (!force && !before.Expired) return before.AccessToken;
            if (before.RefreshToken == _rejectedRefreshToken || DateTime.Now < _refreshBlockedUntil)
                return null;

            var client = ResolveOAuthClient(before);
            if (client is null) return null;

            var form = new Dictionary<string, string>
            {
                ["client_id"] = client.Value.ClientId,
                ["client_secret"] = client.Value.ClientSecret,
                ["refresh_token"] = before.RefreshToken,
                ["grant_type"] = "refresh_token",
            };

            using var req = new HttpRequestMessage(HttpMethod.Post, TokenUrl)
            {
                Content = new FormUrlEncodedContent(form),
            };
            using var res = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode)
            {
                if ((int)res.StatusCode is >= 400 and < 500)
                    _rejectedRefreshToken = before.RefreshToken;
                else
                    _refreshBlockedUntil = DateTime.Now + RefreshRetryDelay;
                return null;
            }

            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            var root = doc.RootElement;
            string access = ReadString(root, "access_token");
            if (access.Length == 0)
            {
                _refreshBlockedUntil = DateTime.Now + RefreshRetryDelay;
                return null;
            }

            long expiresIn = ReadLong(root, "expires_in");
            long newExpiryMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() +
                               (expiresIn > 0 ? expiresIn * 1000L : 3600_000L);
            string idToken = ReadString(root, "id_token");
            string newRefresh = ReadString(root, "refresh_token");

            var fileNode = JsonNode.Parse(await File.ReadAllTextAsync(path, ct).ConfigureAwait(false)) as JsonObject;
            if (fileNode is null) return access;

            // 요청하는 사이 CLI가 먼저 갱신했다면 덮어쓰지 않는다.
            string? currentRefresh = fileNode["refresh_token"]?.GetValue<string>();
            if (!string.Equals(currentRefresh, before.RefreshToken, StringComparison.Ordinal))
                return access;

            fileNode["access_token"] = access;
            fileNode["expiry_date"] = newExpiryMs;
            if (idToken.Length > 0) fileNode["id_token"] = idToken;
            if (newRefresh.Length > 0) fileNode["refresh_token"] = newRefresh;

            string temp = path + ".aiquotatray.tmp";
            await File.WriteAllTextAsync(
                temp,
                fileNode.ToJsonString(new JsonSerializerOptions { WriteIndented = true }),
                ct).ConfigureAwait(false);
            File.Move(temp, path, overwrite: true);

            return access;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            _refreshBlockedUntil = DateTime.Now + RefreshRetryDelay;
            return null;
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    /// <summary>
    /// OAuth 클라이언트 ID·시크릿을 소스 코드에 하드코딩하지 않고
    /// 자격증명 파일 → 환경변수 → 로컬에 설치된 Gemini CLI 패키지 순으로 찾는다.
    /// </summary>
    private (string ClientId, string ClientSecret)? ResolveOAuthClient(GeminiCreds creds)
    {
        if (creds.ClientId.Length > 0 && creds.ClientSecret.Length > 0)
            return (creds.ClientId, creds.ClientSecret);

        string? envId = Environment.GetEnvironmentVariable("GEMINI_OAUTH_CLIENT_ID");
        string? envSecret = Environment.GetEnvironmentVariable("GEMINI_OAUTH_CLIENT_SECRET");
        if (!string.IsNullOrWhiteSpace(envId) && !string.IsNullOrWhiteSpace(envSecret))
            return (envId, envSecret);

        if (_oauthClientSearched) return _cachedOAuthClient;
        _oauthClientSearched = true;
        _cachedOAuthClient = FindGeminiCliOAuthClient();
        return _cachedOAuthClient;
    }

    private static (string ClientId, string ClientSecret)? FindGeminiCliOAuthClient()
    {
        foreach (string dir in CandidateGeminiCliDirs())
        {
            if (!Directory.Exists(dir)) continue;

            // 최신 번들 구조(@google/gemini-cli/bundle/*.js)와 코어 패키지 구조 모두 지원한다.
            var candidates = new List<string>();
            string bundleDir = Path.Combine(dir, "bundle");
            if (Directory.Exists(bundleDir))
                candidates.AddRange(Directory.EnumerateFiles(bundleDir, "*.js"));

            string coreOauth = Path.Combine(dir, "node_modules", "@google", "gemini-cli-core", "dist", "src", "code_assist", "oauth2.js");
            if (File.Exists(coreOauth))
                candidates.Add(coreOauth);

            foreach (string file in candidates)
            {
                try
                {
                    string text = File.ReadAllText(file);
                    var idMatch = ClientIdRegex.Match(text);
                    if (!idMatch.Success) continue;
                    var secretMatch = ClientSecretRegex.Match(text);
                    if (!secretMatch.Success) continue;

                    return (idMatch.Groups[1].Value, secretMatch.Groups[1].Value);
                }
                catch
                {
                    // 읽기 권한이 없거나 파일이 잠겨 있으면 다음 후보를 본다.
                }
            }
        }

        return null;
    }

    private static IEnumerable<string> CandidateGeminiCliDirs()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // PATH에서 gemini 실행 파일이 있는 폴더를 기준으로 node_modules/@google/gemini-cli를 찾는다.
        string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (string entry in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string dir = entry.Trim().Trim('"');
            if (dir.Length == 0) continue;

            foreach (string candidate in new[]
            {
                Path.Combine(dir, "node_modules", "@google", "gemini-cli"),
                Path.Combine(dir, "..", "node_modules", "@google", "gemini-cli"),
            })
            {
                string? full = null;
                try
                {
                    full = Path.GetFullPath(candidate);
                }
                catch { }

                if (full is not null && seen.Add(full)) yield return full;
            }
        }

        // 표준 npm 글로벌 설치 경로(%APPDATA%\npm\node_modules\@google\gemini-cli).
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (!string.IsNullOrEmpty(appData))
        {
            string npmGlobal = Path.Combine(appData, "npm", "node_modules", "@google", "gemini-cli");
            if (seen.Add(npmGlobal)) yield return npmGlobal;
        }
    }

    private static HttpRequestMessage NewAuthorizedPost(string url, string token, string jsonBody)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(jsonBody, Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return req;
    }

    private TimeSpan SetBackoff(HttpResponseMessage res)
    {
        TimeSpan retry = DefaultBackoff;
        if (res.Headers.RetryAfter is { } ra)
        {
            if (ra.Delta is { } delta && delta > TimeSpan.Zero)
                retry = delta;
            else if (ra.Date is { } date)
            {
                var diff = date.LocalDateTime - DateTime.Now;
                if (diff > TimeSpan.Zero) retry = diff;
            }
        }

        if (retry > MaxBackoff) retry = MaxBackoff;
        _blockedUntil = DateTime.Now + retry;
        SaveBlockedUntil(_blockedUntil);
        return retry;
    }

    private static DateTime LoadBlockedUntil()
    {
        try
        {
            if (!File.Exists(BackoffFile)) return DateTime.MinValue;
            using var doc = JsonDocument.Parse(File.ReadAllText(BackoffFile));
            if (doc.RootElement.TryGetProperty("until", out var el) &&
                el.ValueKind == JsonValueKind.String &&
                DateTime.TryParse(el.GetString(), null, DateTimeStyles.RoundtripKind, out var dt))
            {
                return dt.ToLocalTime();
            }
        }
        catch { }

        return DateTime.MinValue;
    }

    private static void SaveBlockedUntil(DateTime until)
    {
        try
        {
            Directory.CreateDirectory(AppSettings.SettingsDirectory);
            string json = JsonSerializer.Serialize(new { until = until.ToUniversalTime().ToString("O") });
            File.WriteAllText(BackoffFile, json);
        }
        catch { }
    }

    private static void ClearBlockedUntil()
    {
        try
        {
            if (File.Exists(BackoffFile)) File.Delete(BackoffFile);
        }
        catch { }
    }

    private static DateTime? ReadResetTime(JsonElement obj, string prop)
    {
        string raw = ReadString(obj, prop);
        if (raw.Length == 0) return null;

        if (DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dto))
            return dto.ToLocalTime().DateTime;

        return null;
    }

    private static string ReadString(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString() ?? ""
            : "";

    private static long ReadLong(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out var el)) return 0;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out long n)) return n;
        if (el.ValueKind == JsonValueKind.String && long.TryParse(el.GetString(), out long s)) return s;
        return 0;
    }
}
