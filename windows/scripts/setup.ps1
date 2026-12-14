# Called by StalwartSetup.exe (elevated). Sets up or removes everything that
# lives outside the install folder: service, firewall, hosts entry, tasks.
param(
    [Parameter(Mandatory)][ValidateSet('Install', 'Uninstall')][string]$Mode,
    [string]$InstallDir,
    [string]$DataDir,
    [string]$BackupDir,
    [switch]$RemoveData
)

$ErrorActionPreference = 'Stop'
$ServiceName = 'Stalwart'
$RegPath = 'HKLM:\SOFTWARE\StalwartWin'
$FirewallRule = 'Stalwart Mail Server'
$HostsTag = '# StalwartWin'
$TaskPath = '\Stalwart\'
$HostsFile = Join-Path $env:SystemRoot 'System32\drivers\etc\hosts'
# mail.local -> 127.0.0.2 (this laptop only); 127.0.0.2:80 is forwarded to the admin
# port so the address needs no port number, without touching anything on 127.0.0.1:80.
$ProxyAddress = '127.0.0.2'

function Set-LocalProxy([int]$adminPort) {
    # Native tools run through cmd so their error text can never abort this script.
    cmd /c "sc.exe config iphlpsvc start= auto >nul 2>&1"
    Start-Service iphlpsvc -ErrorAction SilentlyContinue
    cmd /c "netsh interface portproxy delete v4tov4 listenaddress=$ProxyAddress listenport=80 >nul 2>&1"
    if ($adminPort -gt 0) {
        cmd /c "netsh interface portproxy add v4tov4 listenaddress=$ProxyAddress listenport=80 connectaddress=127.0.0.1 connectport=$adminPort >nul 2>&1"
    }
}

# Runs a setup step; a failure is logged but never stops the rest of setup.
function Invoke-Step([string]$name, [scriptblock]$step) {
    try { & $step }
    catch {
        $msg = "$(Get-Date -Format s) setup step '$name' failed: $($_.Exception.Message)"
        Write-Warning $msg
        if ($DataDir) { Add-Content -Path (Join-Path $DataDir 'logs\setup.log') -Value $msg -ErrorAction SilentlyContinue }
    }
}

function Write-ServiceXml([string]$installDir, [string]$dataDir, [string]$priority = 'normal', [string]$startMode = 'Automatic') {
    $exe = Join-Path $installDir 'bin\stalwart.exe'
    $config = Join-Path $dataDir 'etc\config.json'
    $logs = Join-Path $dataDir 'logs'
    $esc = { param($s) [System.Security.SecurityElement]::Escape($s) }
    $xml = @"
<service>
  <id>$ServiceName</id>
  <name>Stalwart Mail Server</name>
  <description>Stalwart mail server (SMTP, IMAP, JMAP). Managed by Stalwart Control.</description>
  <executable>$(& $esc $exe)</executable>
  <arguments>--config "$(& $esc $config)"</arguments>
  <workingdirectory>$(& $esc $dataDir)</workingdirectory>
  <startmode>$startMode</startmode>
  <priority>$priority</priority>
  <stoptimeout>30 sec</stoptimeout>
  <onfailure action="restart" delay="10 sec"/>
  <onfailure action="restart" delay="30 sec"/>
  <resetfailure>1 hour</resetfailure>
  <logpath>$(& $esc $logs)</logpath>
  <log mode="roll-by-size">
    <sizeThreshold>10240</sizeThreshold>
    <keepFiles>5</keepFiles>
  </log>
</service>
"@
    Set-Content -Path (Join-Path $installDir 'service\StalwartService.xml') -Value $xml -Encoding UTF8
}

function Set-HostsEntry([string]$name) {
    $lines = @(Get-Content $HostsFile -ErrorAction SilentlyContinue | Where-Object { $_ -notlike "*$HostsTag*" })
    if ($name) { $lines += "$ProxyAddress`t$name`t$HostsTag" }
    Set-Content -Path $HostsFile -Value $lines -Encoding ASCII
}

if ($Mode -eq 'Install') {
    foreach ($d in 'etc', 'db', 'logs') { New-Item -ItemType Directory -Force -Path (Join-Path $DataDir $d) | Out-Null }
    New-Item -ItemType Directory -Force -Path $BackupDir | Out-Null

    # Service (WinSW wrapper around stalwart.exe)
    $svcExe = Join-Path $InstallDir 'service\StalwartService.exe'
    $existing = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
    if ($existing) {
        if ($existing.Status -ne 'Stopped') { Stop-Service $ServiceName -Force }
        & $svcExe uninstall | Out-Null
        Start-Sleep -Seconds 2
    }
    $reg = Get-ItemProperty -Path $RegPath -ErrorAction SilentlyContinue
    $priority = if ($reg.EfficientMode -eq 1) { 'belownormal' } else { 'normal' }
    Write-ServiceXml $InstallDir $DataDir $priority 'Automatic'
    & $svcExe install
    if ($LASTEXITCODE -ne 0) { throw "Service install failed ($LASTEXITCODE)" }

    try {
        Invoke-Step 'firewall' {
            # Mail ports only. The admin page (8080) stays local to this laptop.
            Remove-NetFirewallRule -DisplayName $FirewallRule -ErrorAction SilentlyContinue
            New-NetFirewallRule -DisplayName $FirewallRule -Direction Inbound -Protocol TCP `
                -LocalPort 25, 465, 587, 993, 443 -Action Allow -Program (Join-Path $InstallDir 'bin\stalwart.exe') | Out-Null
        }

        Invoke-Step 'local address' {
            # http://mail.local on this laptop only, without a port number
            $hostName = if ($reg.LocalHost) { $reg.LocalHost } else { 'mail.local' }
            Set-HostsEntry $hostName
            $adminPort = if ($reg.AdminPort) { [int]$reg.AdminPort } else { 8080 }
            Set-LocalProxy $adminPort
            Set-ItemProperty -Path $RegPath -Name LocalProxy -Value 1 -Type DWord
        }

        Invoke-Step 'startup tasks' {
            # Stalwart Control: elevated without a UAC prompt, via scheduled tasks
            $appExe = Join-Path $InstallDir 'StalwartControl.exe'
            $user = "$env:USERDOMAIN\$env:USERNAME"
            $principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Highest
            $settings = New-ScheduledTaskSettingsSet -MultipleInstances Parallel -ExecutionTimeLimit ([TimeSpan]::Zero) `
                -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -Priority 5
            Register-ScheduledTask -TaskPath $TaskPath -TaskName 'Control' -Force -Principal $principal -Settings $settings `
                -Action (New-ScheduledTaskAction -Execute $appExe -Argument '--show') | Out-Null
            Register-ScheduledTask -TaskPath $TaskPath -TaskName 'ControlAtLogon' -Force -Principal $principal -Settings $settings `
                -Trigger (New-ScheduledTaskTrigger -AtLogOn -User $user) `
                -Action (New-ScheduledTaskAction -Execute $appExe -Argument '--tray') | Out-Null
        }
    }
    finally {
        # Always start the mail server, whatever happened above.
        Start-Service -Name $ServiceName
    }
}
else {
    Get-Process StalwartControl -ErrorAction SilentlyContinue | Stop-Process -Force
    $svcExe = Join-Path $InstallDir 'service\StalwartService.exe'
    if (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue) {
        Stop-Service $ServiceName -Force -ErrorAction SilentlyContinue
        if (Test-Path $svcExe) { & $svcExe uninstall | Out-Null } else { sc.exe delete $ServiceName | Out-Null }
    }
    Remove-NetFirewallRule -DisplayName $FirewallRule -ErrorAction SilentlyContinue
    Set-HostsEntry $null
    Set-LocalProxy 0
    foreach ($t in 'Control', 'ControlAtLogon', 'Backup') {
        Unregister-ScheduledTask -TaskPath $TaskPath -TaskName $t -Confirm:$false -ErrorAction SilentlyContinue
    }

    # Restore power settings changed by "Keep laptop awake"
    $reg = Get-ItemProperty -Path $RegPath -ErrorAction SilentlyContinue
    if ($reg.KeepAwake -eq 1) {
        if ($null -ne $reg.PrevStandbyAC) { powercfg /setacvalueindex SCHEME_CURRENT SUB_SLEEP STANDBYIDLE $reg.PrevStandbyAC }
        if ($null -ne $reg.PrevHibernateAC) { powercfg /setacvalueindex SCHEME_CURRENT SUB_SLEEP HIBERNATEIDLE $reg.PrevHibernateAC }
        if ($null -ne $reg.PrevLidAC) { powercfg /setacvalueindex SCHEME_CURRENT SUB_BUTTONS LIDACTION $reg.PrevLidAC }
        powercfg /setactive SCHEME_CURRENT
    }

    if ($RemoveData -and $DataDir -and (Test-Path $DataDir)) { Remove-Item -Recurse -Force $DataDir }
    Remove-Item -Path $RegPath -Recurse -Force -ErrorAction SilentlyContinue
}
