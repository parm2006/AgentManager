# Builds Relay.exe, compiles agentmanager.wh.cpp (if Windhawk compiler is installed),
# and packages share\AgentManager-Companion.zip.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem

$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (!(Test-Path -LiteralPath $csc)) { throw "C# compiler not found at $csc" }

$wpf = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\WPF"
$relayOut = Join-Path $PSScriptRoot 'build\Relay'
New-Item -ItemType Directory -Path $relayOut -Force | Out-Null

& $csc /nologo /target:winexe /optimize+ "/out:$relayOut\Relay.exe" `
    "/reference:$wpf\PresentationCore.dll" `
    "/reference:$wpf\PresentationFramework.dll" `
    "/reference:$wpf\WindowsBase.dll" `
    /reference:System.Xaml.dll `
    /reference:System.Web.Extensions.dll `
    (Join-Path $PSScriptRoot 'relay\Notch.cs')
if ($LASTEXITCODE -ne 0) { throw "Failed compiling Relay.exe" }

foreach ($f in 'monitor.cjs','forms.cjs','hook.cjs','setup.cjs','t3.py','studio.cjs','studio.html','README.md') {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "relay\$f") -Destination (Join-Path $relayOut $f) -Force
}

$compStage = Join-Path $env:TEMP ("AMComp-" + [guid]::NewGuid().ToString('N').Substring(0,8))
$compZip = Join-Path $PSScriptRoot 'share\AgentManager-Companion.zip'
New-Item -ItemType Directory -Path (Join-Path $PSScriptRoot 'share'), "$compStage\Relay", "$compStage\QuickKill", "$compStage\t3-chat-sync" -Force | Out-Null
try {
    Copy-Item -Path "$relayOut\*" -Destination "$compStage\Relay" -Force
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'quick-kill\kill-apps.ps1') -Destination "$compStage\QuickKill\kill-apps.ps1" -Force
    foreach ($f in 't3-sync-launch.vbs','t3-sync.ps1','sync_t3.py','README.md','local_config.example.json') {
        $p = Join-Path $PSScriptRoot "t3-chat-sync\$f"
        if (Test-Path -LiteralPath $p) { Copy-Item -LiteralPath $p -Destination "$compStage\t3-chat-sync\$f" -Force }
    }

    $setupCmd = @'
@echo off
cd /d "%~dp0Relay"
where node.exe >nodepaths.tmp 2>nul
if errorlevel 1 (
  echo Node.js is required on PATH for Relay monitoring and IDE hooks.
  pause
  exit /b 1
)
set /p NODEPATH=<nodepaths.tmp
echo %NODEPATH%>node.txt
del nodepaths.tmp
echo Wiring local IDE hooks (Codex, Claude Code, Antigravity, Cursor, VS Code)...
node setup.cjs --interactive
echo.
echo Done! Restart any open IDEs once to load hooks, then enable AgentManager in Windhawk.
pause
'@
    [IO.File]::WriteAllText((Join-Path $compStage 'Setup-Hooks.cmd'), $setupCmd)

    $studioCmd = @'
@echo off
cd /d "%~dp0Relay"
start "" /min node.exe studio.cjs
timeout /t 1 /nobreak >nul
start "" http://127.0.0.1:43771/
'@
    [IO.File]::WriteAllText((Join-Path $compStage 'Open-Relay-Studio.cmd'), $studioCmd)

    if (Test-Path -LiteralPath $compZip) { Remove-Item -LiteralPath $compZip -Force }
    [IO.Compression.ZipFile]::CreateFromDirectory($compStage, $compZip, [IO.Compression.CompressionLevel]::Optimal, $false)
    Write-Host "Built $compZip" -ForegroundColor Green
} finally {
    if (Test-Path -LiteralPath $compStage) { Remove-Item -LiteralPath $compStage -Recurse -Force }
}
