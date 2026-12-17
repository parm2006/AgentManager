# T3 Code chat sync for Windhawk

The **Ctrl+Alt+T** binding opens `t3-sync-launch.vbs` from the installed Windhawk folder. It closes T3 Code, runs incremental sync, and reopens T3 Code. The launcher finds the scripts beside itself so the entire folder can move together. For a custom location, point the `OPEN_TARGET` binding at the launcher in that folder.

The optional `t3-sync-ring.exe` beside the launcher draws one click-through ring around the pointer. The sync reports no percentage. The ring spins until the command finishes and the T3 window appears. It exits on error or if the window has not appeared 60 seconds after a successful command. The sync itself has no new timeout. Running PowerShell directly skips the ring.

To rebuild the helper from this folder with Windhawk's compiler, use PowerShell. For x64, replace `aarch64` with `x86_64`.

```powershell
& 'C:\Program Files\Windhawk\Compiler\bin\clang++.exe' -target aarch64-w64-mingw32 -std=c++17 -O2 -DUNICODE -D_UNICODE -D_WIN32_WINNT=0x0A00 -Wall -Wextra -static -mwindows -municode -s t3-sync-ring.cpp -o t3-sync-ring.exe -lgdiplus -lgdi32 -luser32
```

The sync brings active Codex project chats and top-level Antigravity project chats into T3 Code. It also associates native Codex threads started in T3 Code with their Codex sidebar projects. Each PC uses its own local app data.

Run `powershell -NoProfile -File .\t3-sync.ps1 -DryRun` to preview the sync. Use `-IfClosed` for a background run that skips when T3 Code is running. `-Launch` requests the same behavior as the shortcut. The log is at `%LOCALAPPDATA%\Windhawk\T3ChatSync\sync_t3.log`.

The launcher finds a local Python 3.10 or newer. Set the `T3_SYNC_PYTHON` environment variable to a custom `python.exe` path if needed. `t3-sync.ps1` also accepts `-PythonPath`, `-ConfigPath` and `-LogPath`. Existing Windows path aliases can go in `local_config.json` next to the script. Use `local_config.example.json` as a reference.
