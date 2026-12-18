# AI Quota Tray

See how much of your Claude Code, Codex, and Gemini quota is left — right from the Windows tray.

![.NET](https://img.shields.io/badge/.NET-10.0-512BD4)
![Platform](https://img.shields.io/badge/platform-Windows%2011-0078D4)
![License](https://img.shields.io/badge/license-MIT-green)

This is not a token counter. It shows the **actual limits the servers report** and
when they reset.

<p align="center">
  <img src="docs/images/popup.png" alt="Popup showing Claude, Codex, and Gemini quota (English)" width="340">
  <img src="docs/images/popup-ko.png" alt="Popup showing Claude, Codex, and Gemini quota (Korean)" width="340">
</p>

## Download

**[`AI-Quota-Tray.exe`](https://github.com/1000Pro-1997/AI-Quota-Tray/releases/latest/download/AI-Quota-Tray.exe)** — about 2 MB.

That is all you need. It installs the app, starts it with Windows, and keeps it
up to date on its own. Nothing else to install — not even .NET.

<details>
<summary>Other files on the release page (you can ignore these)</summary>

The release also carries the app itself. The launcher downloads
`AiQuotaTray-standalone.exe` for you, so you only need it if you want to skip
the launcher and manage updates by hand.

| File | Size | Requires | Updates |
|---|---|---|---|
| `AiQuotaTray-standalone.exe` | About 75 MB | Nothing | Manual |

</details>

The launcher installs the app under `%LOCALAPPDATA%\AI Quota Tray`, so it works on
a clean Windows PC without installing .NET. On each launch it applies an update
already downloaded, starts the app immediately, then checks GitHub in the
background. If the network is unavailable, the installed version still starts.

If the tray icon disappears or the app stops, press the Windows key, search for
**AI Quota Tray**, and open it. The launcher creates a per-user Start menu
shortcut when installed or updated (including updates started inside the app);
it restarts a stopped app, or opens the popup of an app that is already running.
The shortcut points to the installed launcher, not the downloaded installer.

### Windows Security exclusion

The launcher is not code-signed. Microsoft Defender's behavior detection can
mistake its startup registration for malware (`Behavior:Win32/Persistence.A!ml`)
and quarantine the installed launcher together with its startup entry and Start
menu shortcut — after that, the app no longer starts with Windows.

So on first install, before copying anything or touching startup, the launcher
asks you to add `%LOCALAPPDATA%\AI Quota Tray` to Windows Security's exclusion
list. **Open exclusion settings** copies the folder path to the clipboard and
opens the Exclusions page; add it as a **Folder** (paste with Ctrl+V), then press
**I added it, continue**. You can also install without the exclusion, at the risk
of a quarantine. The launcher never adds the exclusion itself and cannot check
that it exists — that list is readable only by administrators. It asks again if a
previously installed launcher has gone missing.

Already installed and the app stopped starting with Windows? Add the same folder
exclusion, then download and run `AI-Quota-Tray.exe` again.

## What it shows

| Tool | Limits |
|---|---|
| **Claude** | 5-hour session limit, weekly limit, model-specific weekly limits (e.g. `Weekly Fable`), and when each resets |
| **Codex** | 5-hour and weekly limits, reset times, and plan |
| **Gemini** | 5-hour session and weekly limits (via `agy` CLI), or per-model quota buckets (via OAuth fallback), and when each resets |

Numbers default to what is **left** (`18% left`). Switch to what was **used**
(`82% used`) in Settings. Bar colors tell the tools apart — orange for Claude,
blue for Codex, green for Gemini, all changeable.

If your account has **usage-limit resets**, the Claude card lists the available
Full, session, weekly, or Fable resets with their expiry and time left. Click
the **Usage limit resets** heading to fold or unfold the list; the count stays
visible. Claude and Codex remember their own fold state during refreshes.
Hold **Use reset** for 3 continuous seconds to spend one reset; it cannot be
undone. A short click shows the **Hold for 3 seconds** hint for three seconds
after release. The red gauge fills while held and gradually drains if released
early, without using the reset. Re-pressing requires a fresh 3-second hold.
If the server says the grant cannot be used yet, the card still shows the
balance without an active button. Settings → Tools → Claude details →
**Allow using Claude resets** turns off the Claude buttons without hiding
the balance (on by default).

The Codex card also lists its limit reset credits with their expiry and time
left (`Expires 10/23 · 17d 9h left`). The expiry turns yellow within a week
and red within 3 days. Codex's **Use reset** has the same 3-second hold.
Settings → Tools has shared switches to hide the lists, dates, time left, or
colors (all shown by default).

## Where the data comes from

| Tool | Method | Network |
|---|---|---|
| Claude | Reads the OAuth token from `~/.claude/.credentials.json` (or omp's Claude sign-in if that one has expired), then calls the official usage endpoint | Yes |
| Codex | Calls the same usage endpoint the ChatGPT web page uses, signed in with your Codex token. Falls back to `rate_limits` recorded in `~/.codex/sessions/**/*.jsonl` if the server cannot be reached | Yes |
| Gemini | Runs `agy usage --json` for 5-hour and weekly limits. Falls back to reading `~/.gemini/oauth_creds.json` and calling Google's Code Assist quota endpoint if `agy` is not installed | Yes |

**No API key needed.** If you are signed in to any supported CLI, the app finds it.

Because Codex numbers come from the server, usage from the web, other PCs, or a
Mac is included — not just what this PC ran. If a session-log entry is older than
its reset time, that window is shown as reset instead of a stale percentage.

Claude numbers also come from the server first, so other PCs and the web are
included. The same OAuth usage request asks for available limit resets; these
are occasional account-specific grants, not the ordinary 5-hour/weekly reset
times. Claude Code reports your limits to its own status line every time you
use it; the app keeps those as a fallback for when the usage endpoint is
unreachable or rate-limited (only values from the last 15 minutes). They are
not preferred because they freeze at this PC's last request. To receive them
it registers a small helper script as Claude Code's `statusLine` in
`~/.claude/settings.json` — **only if you have not set one yourself.** An
existing status line is never overwritten. Status-line fallback does not report
limit reset grants.

### How tokens are handled

The Claude credentials file is **read, never written**. Access tokens expire after
a few hours, but Claude Code refreshes them and writes them back — this app just
reads the file again. So it can never log you out.

If you have not run Claude Code in a while and the token has expired, the app
borrows the Claude sign-in kept by omp (`~/.omp/agent/agent.db`), read-only. If
neither is valid you will see "Waiting for token refresh". Running Claude Code once
fixes it.

The usage request identifies itself as the installed Claude CLI
(`User-Agent: claude-cli/<version> (external, cli)`) to receive its optional
limit reset inventory. Other User-Agents may omit the grants or hit a much
stricter rate-limit bucket, causing 429s for hours. The inventory is
undocumented and may change; missing grants are not treated as zero balance.

For Codex the app picks a token in this order:

1. `~/.codex/auth.json`, if it has not expired.
2. The Codex sign-in kept by omp (`~/.omp/agent/agent.db`), read-only. Useful if
   you use Codex models through omp instead of the Codex CLI.
3. **Renew expired Codex sign-in** (Settings → Codex, on by default): the app
   renews `auth.json` the same way the Codex CLI does and writes it back. The Codex
   CLI only renews when it runs, so if you mostly use Codex elsewhere the token
   would otherwise stay expired. Before writing, the app re-reads the file and backs
   off if the CLI renewed it first. Risk: if the CLI renews at exactly the same
   moment, one side may be signed out. Turn the option off to keep the file
   read-only.

For Gemini, the app runs `agy usage --json` first — `agy` manages its own sign-in
and token refresh, and the lookup consumes zero tokens. If `agy` is not installed,
the app falls back to `~/.gemini/oauth_creds.json`. With **Renew expired Gemini
sign-in** enabled (Settings → Tools → Gemini details, on by default), expired
OAuth access tokens are refreshed atomically after re-checking that the CLI did
not renew first; turn the option off to keep the file read-only.

If Claude Code is signed out, the flyout offers **Sign in**. The app starts
`claude auth login` in the background and opens that attempt's authorization URL
in your default browser. If the browser displays a code, reopen the flyout and
paste it into the code field; the login attempt ends after 10 minutes if unfinished.

Usage lookups are read-only, so **they do not consume any of your quota**.
Only a completed **Use reset** hold sends a write request to the provider.
Claude reset redemption uses your existing OAuth sign-in to request an account
organization and spend the selected grant. If the confirmation request loses
its response, the reset may already have been used; check Claude Settings →
Usage before trying again. The app never automatically retries a redemption.

### Privacy

- **Never reads your conversations or prompts.** In Codex session logs it looks
  only for usage entries (`token_count`).
- Nothing is collected or sent anywhere. Requests go only to each service's own
  official endpoint.
- Tokens are never sent anywhere but the service that issued them. The only files
  the app may write a token to are `~/.codex/auth.json` (when **Renew expired
  Codex sign-in** is on) and `~/.gemini/oauth_creds.json` (when **Renew expired
  Gemini sign-in** is on in OAuth fallback mode).
- The only things stored are your settings and the last known numbers, kept in
  `%APPDATA%\AiQuotaTray\`.

## Where it appears

### Tray icon

A colored square with a number — orange for Claude, blue for Codex, green for Gemini. The number
follows your display setting (remaining by default).

<p align="center">
  <img src="docs/images/tray-icon.png" alt="Tray icon showing remaining quota as a colored number" width="260">
</p>

With multiple tools enabled it alternates every 4 seconds. With one, it stays put.

Hover over the icon to see everything without opening the popup: for each tool
its plan and service status, every limit with what is left (or used) and when it
resets, Codex token totals from the last session on this PC, and when it last
refreshed. Windows cuts its own tray tooltips at 127 characters, so the app draws
this one itself.

Windows draws tray icons in a fixed 16×16 square, so it cannot be made wider.
Use the widget bar below for more room.

### Widget bar

An overlay that sits next to the notification area, one row per limit:

<p align="center">
  <img src="docs/images/widgetbar.png" alt="Widget bar next to the notification area" width="600">
</p>

```
[====38%====     3h 39m ]   <- Claude 5-hour (orange)
[==18%==         8h 29m ]   <- Claude weekly
                             [=18%=   21h 41m ]   <- Codex weekly (blue)
```

Rows have fixed slots — session on top, weekly below. If a tool has no session
limit, that slot stays empty, so weekly always lines up.

Model-specific weekly limits (Claude's `Weekly Fable` and the like) always show in
the popup. The bar leaves them out by default to stay at two rows; turn on
**Show model weekly limits** in the Widget tab to add them as a third row.

The filled width matches the number: showing what is left fills by what is left.
Click the bar to open the popup. Hover to see which tool and which limit.

Remaining time recalculates every 30 seconds, independent of the refresh interval.

#### Fitting it to your taskbar

The bar sizes itself to its contents by default. Turn auto-size off to set width
and height by hand, and switch the layout so the two tools stack vertically instead
of sitting side by side.

<p align="center">
  <img src="docs/images/widget-settings.png" alt="Widget settings: size, layout, monitor, and offset" width="440">
</p>

Percentages and reset times can each be hidden — leaving just the bars — and both
have their own font size. On a multi-monitor setup, **Widget monitor** picks which
display hosts the bar; the app places it next to that monitor's notification area.
If your taskbar layout is unusual, turn **Automatic position** off and nudge the bar
with the Left and Up offsets.

**Hide on full screen** is on by default: the bar gets out of the way when a game or
video goes full screen on the monitor it sits on, and comes back when you exit.

**Bring widget to front every** accepts a number of seconds, including decimals
(0.1–3600; 1 by default). It restores the bar above the taskbar without
stealing keyboard focus or changing the usage refresh interval. Full-screen
visibility is still checked every second, regardless of this setting.

#### Colors

Orange for Claude, blue for Codex — click the color chip next to either tool in
Settings to change it. Twelve presets cover most cases; **Custom** opens the Windows
color picker for anything else, and **Reset** puts the original color back.

<p align="center">
  <img src="docs/images/color-picker.png" alt="Color picker with twelve presets" width="300">
</p>

The presets avoid very light shades on purpose, since the percentage is drawn in
white on top of the filled bar.

### Popup

Click the tray icon or the widget bar. Shows every limit in detail, along with each
service's status.

Click again to close, or click anywhere else. Refresh sits next to the title,
Settings is the gear at the top right. Quit lives in the tray icon's right-click
menu.

## Time display

Every limit can show either **how long is left** (`3h 39m`) or **when it resets**
(`at 6:40 PM`). Session and weekly limits are set separately, so you can count down
the 5-hour window while reading the weekly one as a date.

<p align="center">
  <img src="docs/images/display-settings.png" alt="Display settings: language, time display, and number format" width="440">
</p>

The format itself is a template you can edit — `dd"d" hh"h" mm"m" ss"s"` spells out
which units appear and how they are labelled. The two numbers beside it cap how many
units actually show: **Widget** for the bar, **Overlay** for the popup, so the bar
can stay terse (`2d 4h`) while the popup spells it out (`2d 4h 30m 15s`).

Showing seconds makes the display tick every second; otherwise it updates once a
minute. The countdown is recalculated locally, so it keeps moving between refreshes.

## Settings

Settings is split into four tabs — **Tools** (which tools to track and their
details), **Display**, **Widget**, and **General** (refresh interval, startup,
version and updates). Changes apply the moment you make them — there is no Save
button. **AllReset** returns everything to defaults.

The current version sits in the General tab. The app checks GitHub Releases each time it
starts, and again in the background every time you open the popup. The popup check
only peeks at the latest release tag, which does not count against GitHub's API
rate limit; the full release details are fetched only when the tag is newer. Once
a newer version is found, an **Update** button appears next to the settings gear in the popup and the app stops
asking. Pressing it updates right there — the button shows download progress,
then the app restarts into the new version. Settings does not open.
On multi-monitor systems, Settings also lets you choose which display hosts the
widget bar. A GitHub shortcut opens the project homepage directly.

Installations made through `AI-Quota-Tray.exe` update in place: the button
downloads the new build with a progress bar, verifies its SHA256, and turns into
**Restart to apply**. Pressing it hands over to the launcher, which waits for the
app to close, swaps the executable, and starts the new version — no reboot needed.
Portable/manual installations have no launcher to do the swap, so they link to the
release page instead.

Stored in `%APPDATA%\AiQuotaTray\settings.json`.

On first run the app enables only the tools it can actually find, and picks your
Windows display language.

## Language

Ten languages, switchable at any time (applies instantly):

English · 한국어 · 日本語 · 简体中文 · 繁體中文 · Español · Português ·
Deutsch · Français · Русский

To fix a translation or add a language, edit the table in `Services/Strings.cs`.
Missing entries fall back to English, so partial translations are fine.

## Always show on the taskbar

Windows 11 tucks new tray icons into the hidden overflow (`^`). Turn on
**Always show on taskbar** in Settings to pull it out. It is on by default.

It works by finding this app's entry under `HKCU\Control Panel\NotifyIconSettings`
and setting `IsPromoted` to 1. The key name is a hash of the executable path, so
the app matches on `ExecutablePath` instead — which means it works no matter where
you install it.

Windows creates that entry only after Explorer has seen the tray icon, and it
decides when. So the app watches for it and applies the setting once it appears
(every 2 seconds for the first 30, then every minute).

Settings reflects the actual registry state, not a saved value.

## Refresh and rate limits

The Claude usage endpoint is rate limited. To stay under it:

- If the last check was under 60 seconds ago, no new request is made — opening the
  popup repeatedly is safe
- On a 429 it backs off for as long as the server asks (2 minutes if unspecified)
- When a lookup fails it keeps showing the last good numbers and notes why it could
  not refresh
- Good values are saved to `last-usage.json`, so numbers survive a restart even if
  the server is unreachable (up to 12 hours)

Only the **Refresh** button bypasses the 60-second cache — and even it stays quiet
while a 429 backoff is active.

### Start quota windows after reset

Provider-specific settings can send one minimal, tool-free request just after a
Claude or Codex 5-hour or weekly window resets. This starts the selected next
window immediately instead of waiting for your next manual message. Each enabled
option creates its own Windows wake task, so sleeping or hibernating PCs can wake
at the scheduled time. All options are off by default because each request
consumes a small amount of quota.

The request is only `hi`: Claude uses Haiku at low effort; Codex uses
GPT-6 Luna with reasoning disabled. The app waits for the request to finish
before treating a new window as started.

Claude's weekly reset currently does not need a priming request, but the option is
available in case the policy changes. Codex's 5-hour option is also retained while
that limit is temporarily not applied. If the PC sleeps through a scheduled time,
the app skips that request rather than shifting the window late, then waits for
the next point on the original schedule.

Wake timers must be allowed by Windows power settings and supported by the PC
firmware. A fully shut-down PC cannot be woken. Turning the option off removes the
scheduled wake tasks.

## Service status

Each tool's name carries a dot and a word from its public status page.

| Shown | Meaning | Color |
|---|---|---|
| Operational | No problems | Green |
| Degraded | Working but slow or unstable | Orange |
| Partial outage | Some features down | Dark orange |
| Outage | Down | Red |
| Maintenance | Planned work | Blue |

- Claude: https://status.claude.com (Claude Code, Claude API components)
- Codex: https://status.openai.com (Codex in ChatGPT Desktop, Responses, API)

It watches only the components this app actually depends on, and reports the worst
of them.

In the widget bar, trouble turns the usage number red (the time stays normal).
Degraded blinks instead of holding red, since the service still works.

Status is checked every 5 minutes, separately from usage. If it cannot be read,
usage still shows.

## Requirements

- Windows 11 (works on Windows 10, but taskbar pinning is Win11-only)
- [.NET 10 SDK](https://dotnet.microsoft.com/download) to build
- Rust toolchain to build the native launcher
- Signed in to Claude Code or Codex (Codex CLI or omp)

## Build and run

```
cd src/AiUsageTray
dotnet run
```

Single-file build:

```
dotnet publish -c Release
```

Build all three release files:

```powershell
.\build-release.ps1
```

### Command-line flags

- `--flyout` — open the popup right away, skipping the tray. Handy for debugging.

## Notes

Gemini CLI is not supported. Its session logs record neither token usage nor
limits, so there is nothing to show.

## Contributing

Bug reports and ideas are welcome in
[Issues](https://github.com/1000Pro-1997/AI-Quota-Tray/issues). You can also open
it straight from the app — the button at the bottom of Settings, or the tray
icon's right-click menu.

## License

MIT
