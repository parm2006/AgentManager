# Quick App & Process Killer (Auto-Focused Foreground Launch + Dynamic Top Apps + Direct Search)
$Host.UI.RawUI.WindowTitle = "Quick App & Process Killer"

# Force this console window straight to the foreground so typing goes here immediately after Ctrl+Shift+K
function Focus-SelfWindow {
    try {
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class QuickKillFocus {
    [DllImport("kernel32.dll")] public static extern IntPtr GetConsoleWindow();
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    public static void ActivateConsole() {
        IntPtr hwnd = GetConsoleWindow();
        if (hwnd == IntPtr.Zero) return;
        IntPtr fg = GetForegroundWindow();
        uint dummy;
        uint fgThread = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out dummy) : 0;
        uint curThread = GetCurrentThreadId();
        bool attached = false;
        if (fgThread != 0 && fgThread != curThread) attached = AttachThreadInput(curThread, fgThread, true);
        ShowWindow(hwnd, 9); // SW_RESTORE
        SetWindowPos(hwnd, new IntPtr(-1), 0, 0, 0, 0, 0x0003); // TOPMOST momentarily
        SetWindowPos(hwnd, new IntPtr(-2), 0, 0, 0, 0, 0x0003); // NOTOPMOST so normal z-order returns
        BringWindowToTop(hwnd);
        SetForegroundWindow(hwnd);
        if (attached) AttachThreadInput(curThread, fgThread, false);
    }
}
'@ -ErrorAction SilentlyContinue
        [QuickKillFocus]::ActivateConsole()
    } catch {}
}

Focus-SelfWindow

$protected = @(
    'explorer', 'csrss', 'lsass', 'services', 'smss', 'wininit', 'dwm', 'System',
    'Idle', 'svchost', 'Registry', 'MemCompression', 'Memory Compression', 'fontdrvhost',
    'winlogon', 'sihost', 'taskhostw', 'ctfmon', 'RuntimeBroker', 'ShellExperienceHost',
    'StartMenuExperienceHost', 'SearchHost', 'TextInputHost', 'conhost', 'OpenConsole',
    'WindowsTerminal', 'windhawk', 'Relay', 'powershell', 'pwsh'
)

function Parse-Selection($inputStr, $maxVal) {
    $results = [System.Collections.Generic.List[int]]::new()
    if ([string]::IsNullOrWhiteSpace($inputStr)) { return @() }
    if ($inputStr -match '[-,\s]') {
        $tokens = $inputStr -split '[, ]+' | Where-Object { $_ -ne '' }
        foreach ($t in $tokens) {
            if ($t -match '^(\d+)-(\d+)$') {
                $s = [int]$matches[1]; $e = [int]$matches[2]
                if ($s -le $e) {
                    for ($k = $s; $k -le $e; $k++) { if ($k -ge 1 -and $k -le $maxVal) { $results.Add($k) } }
                }
            } elseif ($t -match '^\d+$') {
                $v = [int]$t; if ($v -ge 1 -and $v -le $maxVal) { $results.Add($v) }
            }
        }
    } else {
        $asFull = 0
        if ([int]::TryParse($inputStr, [ref]$asFull) -and $asFull -gt 9 -and $asFull -le $maxVal) {
            $results.Add($asFull)
        } else {
            [char[]]$inputStr | ForEach-Object {
                if ($_ -match '^\d$') {
                    $v = [int][string]$_; if ($v -ge 1 -and $v -le $maxVal) { $results.Add($v) }
                }
            }
        }
    }
    return @($results | Select-Object -Unique)
}

function Invoke-ProcessSearch($query) {
    if ([string]::IsNullOrWhiteSpace($query)) { return $false }
    $clean = $query.Trim().ToLower() -replace '\.exe$', ''
    $found = @(Get-Process -ErrorAction SilentlyContinue | Where-Object {
        $_.Id -ne $PID -and $_.Name -notin $protected -and (
            $_.Name -like "*$clean*" -or
            $_.MainWindowTitle -like "*$clean*" -or
            $_.Description -like "*$clean*"
        )
    })
    if ($found.Count -eq 0) {
        Write-Host "No running processes found matching '$query'." -ForegroundColor Yellow
        Start-Sleep -Milliseconds 1100
        return $false
    }
    $groups = @($found | Group-Object Name | Sort-Object { ($_.Group | Measure-Object WorkingSet64 -Sum).Sum } -Descending)
    Write-Host "`n--- Matches for '$query' ---" -ForegroundColor Cyan
    for ($i = 0; $i -lt $groups.Count; $i++) {
        $g = $groups[$i]
        $mem = [Math]::Round(($g.Group | Measure-Object WorkingSet64 -Sum).Sum / 1MB, 1)
        Write-Host (" [{0}] " -f ($i + 1)) -NoNewline -ForegroundColor Yellow
        Write-Host $g.Name -NoNewline -ForegroundColor White
        Write-Host (" ({0}x, ~{1} MB)" -f $g.Count, $mem) -ForegroundColor Green
    }
    Write-Host " [A] " -NoNewline -ForegroundColor Red; Write-Host "Kill ALL matches" -ForegroundColor White
    Write-Host " [C] " -NoNewline -ForegroundColor Gray; Write-Host "Cancel`n" -ForegroundColor Gray
    $pick = Read-Host "Pick number(s) to kill (e.g. 1-3, 1 4, A)"
    if ($pick -match '^[Aa]$') {
        $found | Stop-Process -Force -ErrorAction SilentlyContinue
        Write-Host "  -> Terminated ALL $($found.Count) processes." -ForegroundColor Green
        Start-Sleep -Milliseconds 900
        return $true
    } elseif ($pick -notmatch '^[Cc]$' -and -not [string]::IsNullOrWhiteSpace($pick)) {
        foreach ($idx in (Parse-Selection $pick $groups.Count)) {
            $grp = $groups[$idx - 1]
            $grp.Group | Stop-Process -Force -ErrorAction SilentlyContinue
            Write-Host "  -> Terminated $($grp.Name) ($($grp.Count) procs)." -ForegroundColor Green
        }
        Start-Sleep -Milliseconds 900
        return $true
    }
    return $false
}

while ($true) {
    [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
    Clear-Host
    Write-Host "=============================================" -ForegroundColor Cyan
    Write-Host "         QUICK APP & PROCESS KILLER          " -ForegroundColor White -BackgroundColor DarkBlue
    Write-Host "=============================================" -ForegroundColor Cyan
    Write-Host " Type number(s) OR type any app name directly`n" -ForegroundColor DarkCyan

    $topGroups = @(Get-Process -ErrorAction SilentlyContinue |
        Where-Object { $_.Id -ne $PID -and $_.Name -notin $protected -and $_.WorkingSet64 -gt 20MB } |
        Group-Object Name |
        Sort-Object { ($_.Group | Measure-Object WorkingSet64 -Sum).Sum } -Descending |
        Select-Object -First 6)

    for ($i = 0; $i -lt $topGroups.Count; $i++) {
        $g = $topGroups[$i]
        $mem = [Math]::Round(($g.Group | Measure-Object WorkingSet64 -Sum).Sum / 1MB, 1)
        Write-Host (" [{0}] " -f ($i + 1)) -NoNewline -ForegroundColor Yellow
        Write-Host ($g.Name.PadRight(24)) -NoNewline -ForegroundColor White
        Write-Host (" ({0} procs, ~{1} MB)" -f $g.Count, $mem) -ForegroundColor Green
    }
    Write-Host " [Q] " -NoNewline -ForegroundColor Red; Write-Host "Quit`n" -ForegroundColor Gray

    $choice = Read-Host "Select number(s) or type app name"
    if ([string]::IsNullOrWhiteSpace($choice)) { continue }
    if ($choice -match '^[Qq]$') { exit 0 }

    if ($choice -match '^[\d\s,-]+$') {
        $picked = Parse-Selection $choice $topGroups.Count
        if ($picked.Count -gt 0) {
            foreach ($idx in $picked) {
                $grp = $topGroups[$idx - 1]
                $grp.Group | Stop-Process -Force -ErrorAction SilentlyContinue
                Write-Host "  -> Terminated $($grp.Name) ($($grp.Count) procs)." -ForegroundColor Green
            }
            Start-Sleep -Milliseconds 900
        }
    } else {
        Invoke-ProcessSearch $choice | Out-Null
    }
}
