using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AiUsageTray.Services;

/// <summary>프로젝트 정보. 문의 창구를 여는 데 쓴다.</summary>
public static class AppInfo
{
    public const string Name = "AI Quota Tray";
    public const string Repository = "https://github.com/1000Pro-1997/AI-Quota-Tray";
    public const string IssuesUrl = Repository + "/issues";

    /// <summary>표시용 버전. 어셈블리에서 읽어 "1.0.0" 형태로.</summary>
    public static string Version =>
        System.Reflection.Assembly.GetExecutingAssembly()
            .GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "1.0.0";
}

/// <summary>사용량을 어느 쪽 기준으로 보여줄지.</summary>
public enum DisplayMode
{
    /// <summary>남은 양. "18% 남음"</summary>
    Remaining,

    /// <summary>쓴 양. "82% 사용"</summary>
    Used,
}

/// <summary>사용자 설정. %APPDATA%\AiUsageTray\settings.json 에 저장된다.</summary>
public sealed class AppSettings
{
    /// <summary>Claude 자격증명 파일 경로. 비우면 기본 위치를 자동 탐지한다.</summary>
    public string ClaudeCredentialsPath { get; set; } = "";

    /// <summary>Codex 세션 로그 폴더. 비우면 기본 위치를 자동 탐지한다.</summary>
    public string CodexSessionsPath { get; set; } = "";

    /// <summary>Gemini CLI 자격증명 파일 경로. 비우면 기본 위치를 자동 탐지한다.</summary>
    public string GeminiCredentialsPath { get; set; } = "";

    public bool ClaudeEnabled { get; set; } = true;
    public bool CodexEnabled { get; set; } = true;
    public bool GeminiEnabled { get; set; } = true;

    /// <summary>자동 새로고침 주기(초).</summary>
    public int RefreshIntervalSeconds { get; set; } = 600;

    public bool StartWithWindows { get; set; } = true;

    /// <summary>공급자별 한도 초기화 직후 최소 요청을 보내 다음 창을 시작한다.</summary>
    public bool ClaudePrimeFiveHour { get; set; } = true;
    public bool ClaudePrimeWeekly { get; set; }
    public bool CodexPrimeFiveHour { get; set; }
    public bool CodexPrimeWeekly { get; set; } = true;

    /// <summary>
    /// Codex CLI 로그인(auth.json)이 만료됐으면 앱이 대신 갱신해 다시 쓴다. CLI는 실행될
    /// 때만 갱신하므로 다른 PC·웹·omp로만 쓰면 만료된 채 남아 서버 값을 못 읽는다.
    /// 대가: CLI가 같은 순간 갱신하면 한쪽 로그인이 풀릴 수 있다.
    /// </summary>
    public bool CodexAutoRefreshLogin { get; set; } = true;

    /// <summary>
    /// Gemini CLI 로그인(oauth_creds.json)이 만료됐으면 앱이 대신 갱신해 다시 쓴다.
    /// 끄면 파일을 읽기 전용으로 유지한다.
    /// </summary>
    public bool GeminiAutoRefreshLogin { get; set; } = true;
    /// <summary>Claude 초기화권 사용 버튼만 끈다. 목록은 계속 표시한다.</summary>
    public bool ClaudeResetActionsEnabled { get; set; } = true;

    /// <summary>팝업의 공급자별 초기화권 목록과 그 만료 표시. 모두 기본으로 보인다.</summary>
    public bool ShowResetCredits { get; set; } = true;
    public bool ShowResetCreditDate { get; set; } = true;
    public bool ShowResetCreditTimeLeft { get; set; } = true;

    /// <summary>만료가 일주일 안이면 노랑, 3일 안이면 빨강으로 칠한다.</summary>
    public bool ResetCreditExpiryColors { get; set; } = true;

    /// <summary>이전 버전 설정을 읽기 위한 호환 필드. 새 UI에서는 사용하지 않는다.</summary>
    [Obsolete("Use the provider-specific primer settings.")]
    public bool KeepFiveHourWindowsAligned { get; set; }

    /// <summary>트레이 아이콘을 숨김 영역에서 꺼내 작업표시줄에 항상 보이게 한다.</summary>
    public bool ShowInTaskbar { get; set; } = true;

    /// <summary>작업표시줄 옆에 가로 막대로 사용량을 항상 띄운다.</summary>
    public bool ShowWidgetBar { get; set; } = true;

    /// <summary>내용에 맞춰 위젯 크기를 자동으로 정한다.</summary>
    public bool WidgetAutoSize { get; set; } = true;

    /// <summary>자동 크기를 껐을 때의 위젯 전체 크기(DIP).</summary>
    public int WidgetWidth { get; set; } = 200;
    public int WidgetHeight { get; set; } = 36;

    /// <summary>도구 블록을 가로로 나열한다. 끄면 세로.</summary>
    public bool WidgetModelsHorizontal { get; set; } = true;

    /// <summary>
    /// 위젯바에 모델별 주간 한도(예: 주간 Fable)를 셋째 줄로 넣는다. 팝업에는 늘 보인다.
    /// 줄이 늘면 막대가 얇아져 기본은 끈다.
    /// </summary>
    public bool WidgetShowModelWeekly { get; set; }

    /// <summary>
    /// 전체화면 앱이 떠 있는 동안 위젯바를 숨긴다.
    /// 작업표시줄이 가려질 때 위젯도 같이 물러나게 하는 장치다.
    /// </summary>
    public bool WidgetHideOnFullScreen { get; set; } = true;

    /// <summary>위젯 Z순서를 다시 올리는 간격(초). 전체화면 감시는 별도로 1초마다 한다.</summary>
    public double WidgetBringToFrontSeconds { get; set; } = 1;

    public bool WidgetShowPercent { get; set; } = true;
    public bool WidgetShowResetTime { get; set; } = true;
    public int WidgetPercentFontSize { get; set; } = 11;
    public int WidgetResetTimeFontSize { get; set; } = 10;

    public TimeDisplayMode SessionTimeDisplayMode { get; set; } = TimeDisplayMode.Remaining;
    public string SessionTimeFormat { get; set; } = "hh\"h\" mm\"m\" ss\"s\"";
    public int SessionTimeMaxParts { get; set; } = 2;
    public int SessionOverlayTimeMaxParts { get; set; } = 4;
    public TimeDisplayMode WeeklyTimeDisplayMode { get; set; } = TimeDisplayMode.Remaining;
    public string WeeklyTimeFormat { get; set; } = "dd\"D\" hh\"h\" mm\"m\" ss\"s\"";
    public int WeeklyTimeMaxParts { get; set; } = 2;
    public int WeeklyOverlayTimeMaxParts { get; set; } = 4;

    /// <summary>위젯바를 띄울 모니터의 Windows 장치 이름. 비우면 주 모니터.</summary>
    public string WidgetMonitorDeviceName { get; set; } = "";

    /// <summary>
    /// 위젯바 위치를 알아서 잡을 것인가. 켜면 알림 영역을 피해 자동으로 붙는다.
    /// 셸을 바꿔 쓰거나 작업표시줄에 다른 도구를 올려 둔 사람은 자동 계산이
    /// 어긋나므로, 끄고 아래 두 값으로 직접 밀어 쓴다.
    /// </summary>
    public bool WidgetAutoOffset { get; set; } = true;

    /// <summary>수동 오프셋. 자동 위치에서 가로로 민 픽셀. 양수면 왼쪽으로.</summary>
    public int WidgetOffsetX { get; set; }

    /// <summary>수동 오프셋. 자동 위치에서 세로로 민 픽셀. 양수면 위로.</summary>
    public int WidgetOffsetY { get; set; }

    /// <summary>설정 마법사를 이미 완료했는지.</summary>
    public bool SetupCompleted { get; set; }

    /// <summary>
    /// 새 버전을 알아서 받아 둘 것인가. 꺼도 확인은 계속한다.
    /// 알림은 받되 언제 받을지는 직접 고르고 싶은 사람이 있다.
    /// </summary>
    public bool AutoUpdate { get; set; } = true;

    /// <summary>UI 언어. 비우면 첫 실행 때 시스템 언어로 정한다.</summary>
    public string Language { get; set; } = "";

    /// <summary>숫자를 남은 양으로 볼지, 쓴 양으로 볼지.</summary>
    public DisplayMode DisplayMode { get; set; } = DisplayMode.Remaining;

    /// <summary>Claude 진행률 바 색. #RRGGBB.</summary>
    public string ClaudeColor { get; set; } = DefaultClaudeColor;

    /// <summary>Codex 진행률 바 색. #RRGGBB.</summary>
    public string CodexColor { get; set; } = DefaultCodexColor;

    /// <summary>Gemini 진행률 바 색. #RRGGBB.</summary>
    public string GeminiColor { get; set; } = DefaultGeminiColor;

    public const string DefaultClaudeColor = "#F7A32D"; // 주황
    public const string DefaultCodexColor = "#58A6FF";  // 파랑
    public const string DefaultGeminiColor = "#34A853"; // 초록

    /// <summary>공급자 이름으로 색을 찾는다. 모르는 이름이면 회색.</summary>
    public string ColorFor(string provider) => provider switch
    {
        "Claude" => ClaudeColor,
        "Codex" => CodexColor,
        "Gemini" => GeminiColor,
        _ => "#8B8B8B",
    };

    // ---- 경로 확정 ----

    [JsonIgnore]
    public string EffectiveClaudePath =>
        !string.IsNullOrWhiteSpace(ClaudeCredentialsPath) ? ClaudeCredentialsPath : DefaultClaudePath;

    [JsonIgnore]
    public string EffectiveCodexPath =>
        !string.IsNullOrWhiteSpace(CodexSessionsPath) ? CodexSessionsPath : DefaultCodexPath;

    [JsonIgnore]
    public string EffectiveGeminiPath =>
        !string.IsNullOrWhiteSpace(GeminiCredentialsPath) ? GeminiCredentialsPath : DefaultGeminiPath;

    public static string DefaultClaudePath =>
        Path.Combine(Home, ".claude", ".credentials.json");

    public static string DefaultCodexPath =>
        Path.Combine(Home, ".codex", "sessions");

    public static string DefaultGeminiPath =>
        Path.Combine(Home, ".gemini", "oauth_creds.json");

    /// <summary>자동 업데이트 런처의 표준 설치 위치.</summary>
    public static string LauncherPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AI Quota Tray", "Launcher.exe");

    public static string PrimerWorkingDirectory => Path.Combine(SettingsDirectory, "primer-workspace");

    private static string Home =>
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    // ---- 저장/불러오기 ----

    public static string SettingsDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AiQuotaTray");

    public static string SettingsFile => Path.Combine(SettingsDirectory, "settings.json");

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    /// <summary>
    /// 설치돼 있는 도구만 켠다. 첫 실행 때 한 번 부른다.
    /// 없는 도구를 켜두면 팝업이 오류로 가득 차 보인다.
    /// </summary>
    public void DetectInstalledTools()
    {
        ClaudeEnabled = File.Exists(EffectiveClaudePath);
        CodexEnabled = Directory.Exists(EffectiveCodexPath);
        GeminiEnabled = GeminiProvider.IsCliAvailable() || File.Exists(EffectiveGeminiPath);

        // 아무것도 없으면 사용자가 나중에 켤 수 있도록 그대로 둔다.
        // 하나라도 켜졌으면 그 상태가 맞다.
        if (!ClaudeEnabled && !CodexEnabled && !GeminiEnabled)
        {
            ClaudeEnabled = true;
            CodexEnabled = true;
            GeminiEnabled = true;
        }
    }

    /// <summary>
    /// 모든 설정을 처음 상태로 되돌린다. 언어와 경로, 색, 표기까지 전부.
    /// </summary>
    public void ResetAll()
    {
        var fresh = new AppSettings();

        ClaudeCredentialsPath = fresh.ClaudeCredentialsPath;
        CodexSessionsPath = fresh.CodexSessionsPath;
        GeminiCredentialsPath = fresh.GeminiCredentialsPath;
        RefreshIntervalSeconds = fresh.RefreshIntervalSeconds;
        StartWithWindows = fresh.StartWithWindows;
        ClaudePrimeFiveHour = fresh.ClaudePrimeFiveHour;
        ClaudePrimeWeekly = fresh.ClaudePrimeWeekly;
        CodexPrimeFiveHour = fresh.CodexPrimeFiveHour;
        CodexPrimeWeekly = fresh.CodexPrimeWeekly;
        CodexAutoRefreshLogin = fresh.CodexAutoRefreshLogin;
        GeminiAutoRefreshLogin = fresh.GeminiAutoRefreshLogin;
        ClaudeResetActionsEnabled = fresh.ClaudeResetActionsEnabled;
        ShowResetCredits = fresh.ShowResetCredits;
        ShowResetCreditDate = fresh.ShowResetCreditDate;
        ShowResetCreditTimeLeft = fresh.ShowResetCreditTimeLeft;
        ResetCreditExpiryColors = fresh.ResetCreditExpiryColors;
#pragma warning disable CS0618
        KeepFiveHourWindowsAligned = fresh.KeepFiveHourWindowsAligned;
#pragma warning restore CS0618
        ShowInTaskbar = fresh.ShowInTaskbar;
        ShowWidgetBar = fresh.ShowWidgetBar;
        WidgetAutoSize = fresh.WidgetAutoSize;
        WidgetWidth = fresh.WidgetWidth;
        WidgetHeight = fresh.WidgetHeight;
        WidgetModelsHorizontal = fresh.WidgetModelsHorizontal;
        WidgetShowModelWeekly = fresh.WidgetShowModelWeekly;
        WidgetHideOnFullScreen = fresh.WidgetHideOnFullScreen;
        WidgetBringToFrontSeconds = fresh.WidgetBringToFrontSeconds;
        WidgetShowPercent = fresh.WidgetShowPercent;
        WidgetShowResetTime = fresh.WidgetShowResetTime;
        WidgetPercentFontSize = fresh.WidgetPercentFontSize;
        WidgetResetTimeFontSize = fresh.WidgetResetTimeFontSize;
        SessionTimeDisplayMode = fresh.SessionTimeDisplayMode;
        SessionTimeFormat = fresh.SessionTimeFormat;
        SessionTimeMaxParts = fresh.SessionTimeMaxParts;
        SessionOverlayTimeMaxParts = fresh.SessionOverlayTimeMaxParts;
        WeeklyTimeDisplayMode = fresh.WeeklyTimeDisplayMode;
        WeeklyTimeFormat = fresh.WeeklyTimeFormat;
        WeeklyTimeMaxParts = fresh.WeeklyTimeMaxParts;
        WeeklyOverlayTimeMaxParts = fresh.WeeklyOverlayTimeMaxParts;
        WidgetMonitorDeviceName = fresh.WidgetMonitorDeviceName;
        WidgetAutoOffset = fresh.WidgetAutoOffset;
        WidgetOffsetX = fresh.WidgetOffsetX;
        WidgetOffsetY = fresh.WidgetOffsetY;
        DisplayMode = fresh.DisplayMode;
        ClaudeColor = fresh.ClaudeColor;
        CodexColor = fresh.CodexColor;
        GeminiColor = fresh.GeminiColor;

        // 언어는 시스템 언어로 되돌린다.
        Language = Strings.DetectSystemLanguage();

        // 도구는 지금 설치된 것에 맞춘다.
        DetectInstalledTools();
    }

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsFile))
            {
                string json = File.ReadAllText(SettingsFile);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOpts);
                if (loaded is not null)
                {
                    // 예전 단일 5시간 옵션을 공급자별 옵션으로 한 번 이관한다.
#pragma warning disable CS0618
                    if (loaded.KeepFiveHourWindowsAligned)
                    {
                        loaded.ClaudePrimeFiveHour = true;
                        loaded.CodexPrimeFiveHour = true;
                        loaded.KeepFiveHourWindowsAligned = false;
                    }
#pragma warning restore CS0618
                    // 너무 짧은 주기는 무의미한 부하만 만든다.
                    if (loaded.RefreshIntervalSeconds < 30) loaded.RefreshIntervalSeconds = 30;
                    loaded.WidgetWidth = Math.Clamp(loaded.WidgetWidth, 80, 1200);
                    loaded.WidgetHeight = Math.Clamp(loaded.WidgetHeight, 24, 600);
                    loaded.WidgetBringToFrontSeconds = double.IsFinite(loaded.WidgetBringToFrontSeconds)
                        ? Math.Clamp(loaded.WidgetBringToFrontSeconds, 0.1, 3600) : 1;
                    loaded.WidgetPercentFontSize = Math.Clamp(loaded.WidgetPercentFontSize, 6, 30);
                    loaded.WidgetResetTimeFontSize = Math.Clamp(loaded.WidgetResetTimeFontSize, 6, 30);
                    loaded.SessionTimeMaxParts = Math.Clamp(loaded.SessionTimeMaxParts, 1, 4);
                    loaded.WeeklyTimeMaxParts = Math.Clamp(loaded.WeeklyTimeMaxParts, 1, 4);
                    loaded.SessionOverlayTimeMaxParts = Math.Clamp(loaded.SessionOverlayTimeMaxParts, 1, 5);
                    loaded.WeeklyOverlayTimeMaxParts = Math.Clamp(loaded.WeeklyOverlayTimeMaxParts, 1, 5);
                    return loaded;
                }
            }
        }
        catch
        {
            // 설정이 깨졌으면 기본값으로 시작한다. 사용자를 막지 않는다.
        }
        return new AppSettings();
    }

    /// <summary>
    /// 설정을 파일에 쓴다. 실패하면 이유를 돌려준다(성공이면 null).
    /// 저장이 조용히 실패하면 사용자가 다음 실행에서야 알게 되므로 감추지 않는다.
    /// </summary>
    public string? Save()
    {
        try
        {
            Directory.CreateDirectory(SettingsDirectory);

            // 쓰는 도중 죽어도 기존 설정이 남도록 임시 파일에 먼저 쓴다.
            string tmp = SettingsFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOpts));
            File.Move(tmp, SettingsFile, overwrite: true);

            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }
}
