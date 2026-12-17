# Relay for Windhawk

Extract the folder first. Double-click Demo.cmd for a separate, simulated preview. It compiles locally with Windows .NET Framework and requires Node on PATH. Hover the center of the primary display's top edge. Pin keeps the list open. Close Relay ends the demo.

## Install on this PC

1. Run Install.cmd from the extracted folder. It compiles Relay.exe, copies its runtime to %LOCALAPPDATA%\AgentRelay, and offers three modes. Choose 2 for notifications or 3 for interactive permission review. Mode 1 leaves existing hook settings unchanged. The installer copies the Windhawk source to the clipboard.
2. In Windhawk create a **new** mod, replace its template with the clipboard contents and compile it. Leave your existing volume and widget mods intact. Enable Relay. If Windhawk does not start the panel, launch %LOCALAPPDATA%\AgentRelay\Relay.exe directly. Close that instance before testing Windhawk startup.
3. Restart agent clients. Review and trust the new Codex hooks in /hooks if prompted. Clients must support local hooks and have Node on PATH. Restart after changing PATH.
4. Try two local sessions. The first waiting request sorts first. Verify that only the primary display shows the notch, then switch primary displays in Windows Settings and check again.

## What happens locally

The companion starts a Node monitor and stops it on exit. It looks for recent Codex and Claude logs, Antigravity desktop, CLI and IDE transcripts, and recognizable processes. It checks process names, command lines and parent windows in memory. A detected app is not proof that a task is running. Unconfirmed sessions may be idle. Logs are heuristic and only the recent four-hour window is scanned. Large transcripts are sampled. Long silent turns can become unconfirmed after 20 minutes. Background tasks, remote sessions, embedded extensions and unsupported clients may be invisible. Counts exclude unconfirmed sessions.

Local state in %LOCALAPPDATA%\AgentRelay can contain project and window names, prompt excerpts, session IDs and temporary tool arguments. It is visible to other processes with your Windows account's access. Avoid interactive mode on untrusted shared machines. No network listener. The primary display is the Windows primary display even if the camera is on another screen. Open attempts a registered Codex thread link, otherwise a uniquely matched app window when available. Terminal tab selection and foreground focus are not guaranteed.

Mode 3 waits up to 45 seconds for a supported Claude Code or Codex PermissionRequest. Review opens the arguments. Allow once requires a second confirmation using the original hook input. Deny applies once. Closing review leaves the request pending until timeout or a decision. Expired, oversized or unsupported requests fall back to the agent. Answer questions and plans in the agent. Antigravity hooks report activity and completion only. Concurrent requests from the same session can replace one another on screen. No Stream Deck profile changes are included.

## Remove or troubleshoot

Disable the Windhawk mod and close the panel. Run node setup.cjs --remove from this folder to remove Relay's hook entries, then restart clients. Setup creates timestamped backups alongside existing settings. Remove the Relay mod in Windhawk and delete the dedicated %LOCALAPPDATA%\AgentRelay folder when no longer needed. For a source build run Build.cmd. Run node test.cjs for isolated event tests and Verify-Windhawk.ps1 to link the three Windows architectures using the installed Windhawk toolchain.
