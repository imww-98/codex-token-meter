# Codex Token Meter

[简体中文](README.md) · [Windows x64 download](https://github.com/imww-98/codex-token-meter/releases/latest) · [MIT license](LICENSE)

A local Windows title-bar companion for Codex Desktop. It tracks the selected conversation even when a different task is generating output in the background. The interface is in Simplified Chinese.

<p align="center"><img src="docs/titlebar.png" width="510" alt="Estimated tokens per second, selected conversation, daily total and remaining weekly quota"></p>

<p align="center"><img src="docs/details.png" width="380" alt="Breakdown for the selected conversation using synthetic data"></p>

All screenshots use synthetic data.

## Run

1. Open Codex Desktop on Windows x64. Windows 11 with .NET Framework 4.8 is recommended.
2. Download `CodexMeter.exe` from [Releases](https://github.com/imww-98/codex-token-meter/releases/latest). The binary is unsigned. Compare `Get-FileHash .\CodexMeter.exe -Algorithm SHA256` against the release's `SHA256SUMS.txt`, or build it yourself.
3. Run the executable and return to Codex. The overlay follows the foreground window. It hides and pauses reads when you switch apps.

| Label | Meaning |
| --- | --- |
| 本对话 | Cumulative tokens for the selected conversation. Click for details, hover for exact values |
| 今日 | Today's local total across conversations, deduplicated by response ID |
| 本轮 | Usage for the latest user turn in the selected thread |
| 周剩余 | Remaining weekly allowance, if the client reports one |
| 跟随 Codex 窗口 | Follow the Codex window. Turn this off for a standalone widget |
| 登录时启动 | Start on sign-in, disabled by default |

Drag horizontally to reposition the strip. Right-click the strip or tray icon for options. Narrow windows prioritize the conversation counter. Multiple windows share the desktop client's last saved selection.

## Measurements and privacy

The meter reads usage and timing events from local `rollout-*.jsonl` files under `CODEX_HOME` or `%USERPROFILE%\.codex`. It uses Windows SQLite in read-only mode for the current local conversation mapping in `.codex-global-state.sqlite` and a fallback count in `state_5.sqlite`. An approximate historical count has a `≈` prefix. Unavailable counts display a dash. The client can change these formats.

The rate is estimated after each timed output, including reasoning. The graph shows up to 20 samples in completion order. Cached input is already included in total input. Repeated context, missing files, archived compressed logs and activity on other devices can affect comparisons. Treat quota values as snapshots and rely on the official account page for billing.

No API key, network requests, credential access or client patching are required. Preferences are stored in `%LOCALAPPDATA%\CodexMeter\options.ini`. This independent community project is unaffiliated with OpenAI.

## Build and verify

Run these commands in PowerShell on Windows x64.

```powershell
.\build.ps1
.\validate.ps1
```

The executable is written to `bin\CodexMeter.exe`. Default tests use synthetic data. Use `.\validate.ps1 -Demo` to regenerate public screenshots or `.\validate.ps1 -Live` to test with local activity from today.

For a per-user installation, run `.\install.ps1` after building. Add `-EnableLoginStart` to opt into launching on sign-in. Uninstall through Windows Settings. For portable use, disable start on sign-in, exit via the tray, then delete the executable.

Please remove identifying details before filing [issues](https://github.com/imww-98/codex-token-meter/issues). Never attach raw session logs, local databases or login files.
