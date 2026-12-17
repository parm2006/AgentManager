[CmdletBinding()]
param(
    [switch]$IfClosed,
    [switch]$Launch,
    [switch]$DryRun,
    [string]$PythonPath = $env:T3_SYNC_PYTHON,
    [string]$ConfigPath,
    [string]$LogPath = (Join-Path $env:LOCALAPPDATA 'Windhawk\T3ChatSync\sync_t3.log')
)

$ErrorActionPreference = 'Stop'
if (-not $ConfigPath) { $ConfigPath = Join-Path $PSScriptRoot 'local_config.json' }

function Find-SyncPython {
    if ($PythonPath) {
        if (-not (Test-Path -LiteralPath $PythonPath -PathType Leaf)) {
            throw "Python executable not found at '$PythonPath'. Check T3_SYNC_PYTHON."
        }
        return $PythonPath
    }

    $pathPython = Get-Command python.exe -CommandType Application -All -ErrorAction SilentlyContinue |
        Where-Object { $_.Source -notlike '*\Microsoft\WindowsApps\*' } |
        ForEach-Object Source
    $pythonHome = Join-Path $env:LOCALAPPDATA 'Programs\Python'
    $installedPython = Get-ChildItem -LiteralPath $pythonHome -Directory -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -match '^Python3\d{2}(?:-arm64|-32)?$' } |
        Sort-Object { [int]($_.Name -replace '^Python(\d+).*$', '$1') } -Descending |
        ForEach-Object { Join-Path $_.FullName 'python.exe' }
    $uvPython = Get-ChildItem -LiteralPath (Join-Path $env:USERPROFILE '.local\bin') -Filter 'python3.*.exe' -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -match '^python3\.(?:1[0-9]|[2-9][0-9])\.exe$' } |
        Sort-Object Name -Descending |
        ForEach-Object FullName
    $candidates = @($pathPython) + @($installedPython) + @($uvPython) |
        Where-Object { $_ -and (Test-Path -LiteralPath $_ -PathType Leaf) }
    if (-not $candidates) { throw 'T3 Code sync needs Python 3.10 or newer. Set T3_SYNC_PYTHON to its python.exe path.' }
    foreach ($candidate in $candidates) {
        # Probe quietly so an unavailable or older installation can be skipped.
        $version = & $candidate -B -c 'import sqlite3, sys; print(int(sys.version_info >= (3, 10)))' 2>$null
        if ($LASTEXITCODE -eq 0 -and $version -eq '1') { return $candidate }
    }
    throw 'No working Python 3.10 or newer with SQLite was found. Set T3_SYNC_PYTHON to a working python.exe.'
}

$logDirectory = Split-Path -Parent ([IO.Path]::GetFullPath($LogPath))
New-Item -ItemType Directory -Path $logDirectory -Force | Out-Null
try {
    $python = Find-SyncPython
    $arguments = @('-B', (Join-Path $PSScriptRoot 'sync_t3.py'), '--config', $ConfigPath, '--log-file', $LogPath)
    if ($IfClosed) { $arguments += '--if-closed' }
    if ($Launch) { $arguments += '--stop-and-launch' }
    if ($DryRun) { $arguments += '--dry-run' }

    # Capture Python's diagnostic stream in the log, including for hidden runs.
    $ErrorActionPreference = 'Continue'
    $result = & $python @arguments 2>&1
    $processExit = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    if ($processExit -ne 0) { throw ($result | Out-String).Trim() }
    $result
} catch {
    Add-Content -LiteralPath $LogPath -Encoding UTF8 -Value "[$(Get-Date -Format s)] ERROR: $($_.Exception.Message)"
    Write-Error -ErrorAction Continue $_.Exception.Message
    exit 1
}
