# Stalwart backup: stops the server for a few seconds so the database is
# consistent, zips the data folder (without logs), restarts it, and keeps
# only the newest N backups. Used by the scheduled task and "Backup Now".
param(
    [string]$DataDir,
    [string]$BackupDir,
    [int]$Keep = 0
)

$ErrorActionPreference = 'Stop'
$ServiceName = 'Stalwart'
$RegPath = 'HKLM:\SOFTWARE\StalwartWin'

$reg = Get-ItemProperty -Path $RegPath -ErrorAction SilentlyContinue
if (-not $DataDir)   { $DataDir   = $reg.DataDir }
if (-not $BackupDir) { $BackupDir = $reg.BackupDir }
if ($Keep -le 0)     { $Keep = if ($reg.BackupKeep) { [int]$reg.BackupKeep } else { 7 } }

if (-not $DataDir -or -not (Test-Path $DataDir)) { throw "Data folder not found: $DataDir" }
if (-not $BackupDir) { throw 'Backup folder is not set.' }
New-Item -ItemType Directory -Force -Path $BackupDir | Out-Null

$logFile = Join-Path $BackupDir 'backup-log.txt'
function Write-Log([string]$msg) {
    "$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')  $msg" | Add-Content -Path $logFile -Encoding UTF8
}

Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem

$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$zipPath = Join-Path $BackupDir "stalwart-backup-$stamp.zip"
$tmpPath = "$zipPath.partial"

$svc = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
$wasRunning = $svc -and $svc.Status -eq 'Running'

try {
    if ($wasRunning) {
        Stop-Service -Name $ServiceName -Force
        (Get-Service $ServiceName).WaitForStatus('Stopped', [TimeSpan]::FromSeconds(60))
    }

    $root = (Resolve-Path $DataDir).Path.TrimEnd('\')
    $zip = [System.IO.Compression.ZipFile]::Open($tmpPath, 'Create')
    try {
        Get-ChildItem -Path $root -Recurse -File -Force | Where-Object {
            $rel = $_.FullName.Substring($root.Length + 1)
            -not ($rel -like 'logs\*')
        } | ForEach-Object {
            $rel = $_.FullName.Substring($root.Length + 1)
            [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $zip, $_.FullName, $rel.Replace('\', '/'),
                [System.IO.Compression.CompressionLevel]::Optimal) | Out-Null
        }
    } finally {
        $zip.Dispose()
    }
    Move-Item -Path $tmpPath -Destination $zipPath -Force
}
catch {
    Remove-Item -Path $tmpPath -Force -ErrorAction SilentlyContinue
    Write-Log "FAILED: $($_.Exception.Message)"
    throw
}
finally {
    if ($wasRunning) { Start-Service -Name $ServiceName }
}

# Keep only the newest $Keep backups.
Get-ChildItem -Path $BackupDir -Filter 'stalwart-backup-*.zip' |
    Sort-Object Name -Descending | Select-Object -Skip $Keep |
    Remove-Item -Force

$sizeMb = [math]::Round((Get-Item $zipPath).Length / 1MB, 1)
Write-Log "OK: $zipPath ($sizeMb MB)"
Write-Output $zipPath
