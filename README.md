# AI Usage Monitor

A small portable Windows widget for monitoring **Claude Code**, **Codex**, **Z.ai GLM Coding Plan**, and **Alibaba Cloud Model Studio Token Plan** usage limits, plus prepaid balances on **OpenRouter**, **nano-gpt.com**, and **Venice.ai**. It lives in the system tray, can stay on top, and keeps its settings beside the EXE.

Download the portable Windows x64 executable from [GitHub Releases](https://github.com/jpribil/ai-usage/releases).

## Preview

<p align="center">
  <img src="docs/images/widget-dark.png" alt="AI Usage Monitor in dark mode" width="300">
  <img src="docs/images/widget-light.png" alt="AI Usage Monitor in light mode" width="300">
</p>

<p align="center"><em>Dark and light widget themes in an earlier release.</em></p>

## Features

- Shows Claude Code's five-hour and seven-day usage limits, including reset times.
- Shows Codex's five-hour and seven-day limits, plus available reset credits when provided by the account.
- Shows Z.ai GLM Coding Plan's five-hour quota and the weekly quota when the plan provides it. The card is hidden by default. Enable **Z.ai / GLM Coding** in the menu to start monitoring and receive armed reset notifications.
- Shows the monthly Credits quota of an Alibaba Cloud Model Studio **Token Plan** (Personal Edition) with its reset countdown and an armed reset notification. A **Night Mode** badge marks Alibaba's nightly Credits discount for selected models (22:00–08:00 Beijing time): green with its end time while it runs, otherwise grey with its next start, both in local time. The card is hidden by default; enable **Alibaba Token Plan** in the menu.
- Shows the remaining USD balance for OpenRouter, nano-gpt.com, and Venice.ai.
- Clicking a router balance opens the provider's balance dashboard.
- Refreshes automatically every 1, 5, 15, or 60 minutes, or on demand from the menu.
- Sends a one-time [ntfy.sh](https://ntfy.sh) notification when an armed limit resets. The checkbox is cleared only after successful delivery, and the channel dialog includes a test-send button.
- Supports Czech and English, dark/light themes, Windows startup, and always-on-top mode.
- Checks GitHub for newer releases.

## Data sources

The widget does not estimate usage or send it through a separate application server. It reads data directly from the signed-in account or the provider API on the user's computer.

| Service | What the widget displays | Source |
| --- | --- | --- |
| Claude Code | Five-hour and seven-day usage, reset time | The Claude Code login token from `%USERPROFILE%\\.claude\\.credentials.json`, or from a detected WSL distribution; queried through the Anthropic OAuth usage endpoint. The standard `%USERPROFILE%\\.local\\bin\\claude.exe` renews the login when needed. If the main response does not include limits, the app reads Anthropic API rate-limit response headers. |
| Codex | Five-hour and seven-day usage, reset time, available reset credits | The Codex login token from `%USERPROFILE%\\.codex\\auth.json` (or `CODEX_HOME\\auth.json`); queried through the ChatGPT/Codex account usage endpoint. |
| Z.ai GLM Coding Plan | Five-hour and weekly quota usage, reset time | Z.ai's `GET /api/monitor/usage/quota/limit` monitor endpoint, using a Z.ai GLM Coding Plan API key. The endpoint and quota format are used by Z.ai's official [Usage Query plugin](https://github.com/zai-org/zai-coding-plugins). Z.ai reports the percentage consumed; the widget shows it consistently with the other usage cards. |
| Alibaba Token Plan | Monthly Credits quota usage, reset time | The official [Model Studio CLI](https://www.alibabacloud.com/help/en/model-studio/cli/usage-quota) (`bailian-cli`), run hidden as `bl usage token-plan --output json`. The CLI uses your Alibaba Cloud console sign-in (OAuth), not the plan's `sk-sp-` API key, so the key is never used outside coding tools. The night-discount badge follows Alibaba's published schedule; Alibaba exposes no API for it. |
| OpenRouter | Remaining prepaid USD | `GET /api/v1/credits`; the app calculates `total_credits − total_usage`. An OpenRouter **management API key** is required. |
| nano-gpt.com | Current USD balance | `POST /api/check-balance` with the `x-api-key` header. A nano-gpt.com API key is required. |
| Venice.ai | Prepaid USD balance | [`GET /api/v1/api_keys/rate_limits`](https://docs.venice.ai/api-reference/endpoint/api_keys/rate_limits) with a Venice API key. The widget reads `data.balances.USD`. DIEM and bundled credits are available separately in the Venice dashboard. |

The router rows link to [OpenRouter Credits](https://openrouter.ai/settings/credits), the [nano-gpt.com balance page](https://nano-gpt.com/balance), and the [Venice API dashboard](https://venice.ai/settings/api).

## Getting started

1. Download `AIUsageMonitor.exe` from [Releases](https://github.com/jpribil/ai-usage/releases) into a folder of your choice.
2. Install the **.NET 8 Windows Desktop Runtime (x64)**. The EXE is intentionally framework-dependent to keep it small.
3. Start the application. Claude Code and Codex work when their respective CLIs are signed in.
4. Open **API keys…** from the widget or tray menu to enter keys for OpenRouter, nano-gpt.com, Venice.ai, and Z.ai. Generate your Venice key in the [Venice API dashboard](https://venice.ai/settings/api).
5. To monitor Z.ai, enter your GLM Coding Plan key and turn on **Z.ai / GLM Coding** in the menu.
6. To monitor an Alibaba Token Plan, install the CLI with `npm i -g bailian-cli`, sign in once with `bl auth login --oauth --console-site international` (omit `--console-site` for the China site), and turn on **Alibaba Token Plan** in the menu. If `%APPDATA%\npm` is not on PATH, run the CLI as `node "%APPDATA%\npm\node_modules\bailian-cli\dist\bailian.mjs"`; the widget finds it there. The CLI requires its `%USERPROFILE%\.bailian` folder to be accessible only to you, SYSTEM, and Administrators.

Right-click opens the full menu: manual refresh, refresh interval, appearance, language, notifications, Windows startup, update checks, and exit. Double-clicking the tray icon hides or shows the widget.

## Privacy and local files

- `settings.json` is created **next to the EXE**, never in AppData.
- Z.ai and router API keys are encrypted with Windows DPAPI for the current user before being written to settings.
- The Alibaba Model Studio CLI keeps its OAuth session in `%USERPROFILE%\.bailian`; the widget only runs the CLI and never reads those files. The widget runs it with `DO_NOT_TRACK=1`, so its background calls send no CLI telemetry.
- Claude Code and Codex login tokens are read from their existing local files only; this application does not modify them.
- The diagnostic log is at `%TEMP%\\ai-usage-monitor.log`; startup failures are recorded separately in `%TEMP%\\ai-usage-monitor-startup-errors.log`.

Update checks use the public GitHub Releases API and do not require a GitHub token.

## Development and releases

```powershell
dotnet build .\src\AIUsageMonitor\AIUsageMonitor.csproj -c Release
.\tools\release.ps1 -Version '2.32'
```

The release script publishes the EXE to `publish\\win-x64`, stops only the previously running copy from that folder, starts the app after building, and creates a commit and tag. GitHub Actions attaches the EXE to the release.

This README is part of every release: it must be updated whenever functionality, data sources, permissions, or installation change.
