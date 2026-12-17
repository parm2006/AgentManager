# AgentManager

An all-in-one AI agent notch controller and developer workflow toolkit for Windows, powered by [Windhawk](https://windhawk.net/).

**[Install via Windhawk Mod Store (`agent-manager`)](https://windhawk.net/mods/agent-manager)** ([Store PR #8853](https://github.com/ramensoftware/windhawk-mods/pull/8853)) · **[Download Companion Pack (`v1.0.0`)](https://github.com/parm2006/AgentManager/releases/latest)**

![AgentManager Relay Notch](assets/relay-preview.png)

## Features

### 1. Relay — Primary-Display AI Agent Notch
- **Fluid Mac-style top-center notch** pinned to your primary monitor only (hover to expand, animated ambient glow, zero focus theft).
- **Monitors all major AI coding agents locally** (no cloud accounts or telemetry):
  - **Claude Code**, **Codex**, **T3 Code**, **Antigravity**, **Cursor**, and **VS Code (Copilot)**.
  - Automatically filters out internal subagents/workers so only your top-level chats appear.
- **Actionable inline controls**:
  - Brand-new permission requests and questions pop up immediately without shifting layout when hovered; glance-to-dismiss returns them cleanly to the compact idle counter (`X chats · Y to review`).
  - Inline permission review & question replies for Claude Code and Codex, with keyboard shortcuts (`A` allow, `D` deny, `Esc` close).
  - Hover any non-running green status dot to reveal a red `×` dismiss button (hides the chat until a newer message or running state reactivates it).
- **Rich developer telemetry**:
  - Live context percentage, real local 5-hour & weekly rate-limit arcs (turns red when weekly remaining is ≤ 15%), git branch / worktree pills, active tool names, and a built-in **Local Dev Servers** drawer (`Open` / `Stop`).
  - Optional **Relay Studio** (`Open-Relay-Studio.cmd` → `http://127.0.0.1:43771/`) for live tuning of notch width, speed, hover delay, and completion chime.

![Relay Connections Drawer](assets/relay-connections.png)

### 2. Global Developer Shortcuts (Built into the Windhawk Mod)

| Shortcut | Action | Notes |
| --- | --- | --- |
| `Ctrl+Shift+W` | Close active window | Sends normal `SC_CLOSE`; ignores desktop/taskbar, never force-kills |
| `Ctrl+Alt+A` | Open PowerShell | Launches at normal desktop user privileges |
| `Ctrl+Shift+K` | Quick App & Process Killer | Launches straight into foreground keyboard focus so you can type immediately |
| `Ctrl+Alt+T` | T3 Code Chat Sync | Syncs local chats into T3 Code; **silently does nothing** if T3 Code isn't installed |
| `Ctrl+Alt+C` | Auto-clicker toggle | Left-clicks every 10 ms at the cursor; set to `Off` in Settings to disable |

Every shortcut is customizable in Windhawk's **AgentManager → Settings** tab.

---

## Installation

### Option A: Windhawk Mod Store (Recommended)

1. Install **AgentManager** (`agent-manager`) from the [Windhawk Mod Store](https://windhawk.net/mods/agent-manager).
   - Built-in shortcuts (`Ctrl+Shift+W`, `Ctrl+Alt+A`, `Ctrl+Alt+C`) work immediately with no extra files.
2. To enable the **Agent Notch**, **Quick Killer**, and optional **T3 Sync**:
   - Download `AgentManager-Companion.zip` from the [latest GitHub Release](https://github.com/parm2006/AgentManager/releases/latest).
   - Extract it into `%LOCALAPPDATA%\AgentManager` (or any folder, then set `Companion files folder` in Windhawk Settings).
   - Double-click `Setup-Hooks.cmd` once (requires Node.js on `PATH`) to wire IDE hooks.
   - Toggle **AgentManager** off and back on in Windhawk.

### Option B: Build from Source

Requires Windows 10/11, .NET Framework 4.x (`csc.exe` built into Windows), Node.js, and Windhawk (for compiling `agentmanager.wh.cpp`).

```powershell
.\build-companion.ps1
```

Outputs `build\Relay\Relay.exe`, compiled Windhawk DLLs (`x64`, `x86`, `arm64`), and `share\AgentManager-Companion.zip`.

---

## Privacy & Security

- **100% local**: Relay only reads local agent session logs, local SQLite projections (read-only), and local hook events under `%LOCALAPPDATA%\AgentRelay`. Nothing leaves your machine.
- **Signed interactive approvals**: Permission grants and question answers between `Relay.exe` and `hook.cjs` use per-session RSA-2048 signatures.

## License

MIT — see [LICENSE](LICENSE).
