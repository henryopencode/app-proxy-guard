# Install, update, sync, or restore Antigravity's private proxy guard on Windows.
[CmdletBinding()]
param(
    [switch]$UpdateMonitor,
    [switch]$UpdateLauncher,
    [switch]$UpdateGuard,
    [switch]$SyncNode,
    [switch]$Restore,
    [switch]$Status,
    [switch]$SkipBuild,
    [string]$Node = "",
    [string]$Country = "",
    [string]$Interface = "",
    [string]$CorePath = "",
    [string]$AppPath = "",
    [string]$ClashConfig = "",
    [int]$UpstreamPort = 0,
    [int]$RelayPort = 0,
    [Nullable[bool]]$PinIP = $null
)

$ErrorActionPreference = "Stop"

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$RepoRoot = Split-Path -Parent $ScriptDir
$BuildDir = Join-Path $RepoRoot "build\windows"
$OutputDir = Join-Path $RepoRoot "outputs\windows"

$Root = if (-not [string]::IsNullOrWhiteSpace($env:APP_PROXY_GUARD_ROOT)) {
    $env:APP_PROXY_GUARD_ROOT
} else {
    Join-Path $env:LOCALAPPDATA "AntigravityTunnel"
}
$BinDir = Join-Path $Root "bin"
$MonitorJson = Join-Path $Root "monitor.json"
$NodeYaml = Join-Path $Root "node.yaml"
$StateJson = Join-Path $Root "install-state.json"
$StatusJson = Join-Path $Root "guard-status.json"

$GuardExe = Join-Path $BinDir "TunnelGuard.exe"
$MonitorExe = Join-Path $BinDir "RouteMonitor.exe"
$LauncherExe = Join-Path $BinDir "AntigravityLauncher.exe"

function Write-Utf8NoBom {
    param([string]$Path, [string]$Text)
    $parent = Split-Path -Parent $Path
    if (-not [string]::IsNullOrEmpty($parent)) {
        New-Item -ItemType Directory -Force -Path $parent | Out-Null
    }
    [System.IO.File]::WriteAllText($Path, $Text, [System.Text.UTF8Encoding]::new($false))
}

function Read-JsonFile {
    param([string]$Path)
    if (-not (Test-Path $Path)) { return $null }
    try {
        return ([System.IO.File]::ReadAllText($Path, [System.Text.Encoding]::UTF8) | ConvertFrom-Json)
    } catch {
        return $null
    }
}

function Ensure-Built {
    if ($SkipBuild) { return }
    & (Join-Path $ScriptDir "build.ps1") -OutDir $BuildDir
}

function Set-PrivateAcl {
    param([string]$Path)
    try {
        $user = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name
        & icacls $Path /inheritance:r /grant:r "${user}:(OI)(CI)F" /Q 2>&1 | Out-Null
    } catch {
    }
}

function Find-AntigravityExe {
    param([string]$Explicit)
    if (-not [string]::IsNullOrWhiteSpace($Explicit)) {
        if (-not (Test-Path $Explicit)) { throw "指定的 Antigravity 路径不存在：$Explicit" }
        return (Resolve-Path $Explicit).Path
    }
    $candidates = @(
        (Join-Path $env:LOCALAPPDATA "Programs\antigravity\Antigravity.exe"),
        (Join-Path $env:ProgramFiles "Antigravity\Antigravity.exe"),
        (Join-Path ${env:ProgramFiles(x86)} "Antigravity\Antigravity.exe")
    )
    foreach ($c in $candidates) {
        if ($c -and (Test-Path $c)) { return (Resolve-Path $c).Path }
    }
    throw "未找到 Antigravity.exe，请通过 -AppPath 指定路径。"
}

function Find-MihomoCore {
    param([string]$Explicit)
    if (-not [string]::IsNullOrWhiteSpace($Explicit)) {
        if (-not (Test-Path $Explicit)) { throw "指定的 mihomo 核心不存在：$Explicit" }
        return (Resolve-Path $Explicit).Path
    }
    $candidates = @(
        "D:\Clash Verge\verge-mihomo.exe",
        (Join-Path $env:ProgramFiles "Clash Verge\verge-mihomo.exe"),
        (Join-Path $env:LOCALAPPDATA "Programs\Clash Verge\verge-mihomo.exe"),
        (Join-Path $env:ProgramFiles "Clash Party\resources\sidecar\mihomo.exe"),
        (Join-Path $env:LOCALAPPDATA "Programs\Clash Party\resources\sidecar\mihomo.exe"),
        (Join-Path $env:ProgramFiles "Clash Nyanpasu\mihomo.exe")
    )
    foreach ($c in $candidates) {
        if ($c -and (Test-Path $c)) { return (Resolve-Path $c).Path }
    }
    # Check running mihomo process path
    $running = Get-CimInstance Win32_Process | Where-Object { $_.Name -match 'mihomo' -and $_.ExecutablePath } | Select-Object -First 1
    if ($running -and (Test-Path $running.ExecutablePath)) {
        return $running.ExecutablePath
    }
    $cmd = Get-Command "mihomo.exe" -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    throw "未找到 verge-mihomo.exe / mihomo.exe，请通过 -CorePath 指定路径。"
}

function Find-ClashConfig {
    param([string]$Explicit)
    if (-not [string]::IsNullOrWhiteSpace($Explicit)) {
        if (-not (Test-Path $Explicit)) { throw "指定的 Clash 配置文件不存在：$Explicit" }
        return (Resolve-Path $Explicit).Path
    }
    $candidates = @(
        (Join-Path $env:APPDATA "io.github.clash-verge-rev.clash-verge-rev\clash-verge.yaml"),
        (Join-Path $env:APPDATA "mihomo-party\work\config.yaml"),
        (Join-Path $env:USERPROFILE ".config\mihomo\config.yaml")
    )
    foreach ($c in $candidates) {
        if ($c -and (Test-Path $c)) { return (Resolve-Path $c).Path }
    }
    throw "未找到 Clash 配置文件（clash-verge.yaml / config.yaml），请通过 -ClashConfig 指定路径。"
}

function Parse-ProxyEntries {
    param([string]$YamlPath)
    $lines = [System.IO.File]::ReadAllLines($YamlPath, [System.Text.Encoding]::UTF8)
    $inProxies = $false
    $itemIndent = -1
    $currentLines = New-Object System.Collections.Generic.List[string]
    $script:parsedEntries = @()

    function Flush-Entry {
        if ($currentLines.Count -eq 0) { return }
        $name = $null
        foreach ($cl in $currentLines) {
            if ($cl -match '^\s*-\s*\{') {
                if ($cl -match 'name\s*:\s*[''"]?([^,''"}]+)[''"]?') {
                    $name = $Matches[1].Trim()
                    break
                }
            } elseif ($cl -match '^\s*(?:-\s+)?name\s*:\s*(.+)$') {
                $name = $Matches[1].Trim().Trim("'").Trim('"')
                break
            }
        }
        if ($name) {
            $script:parsedEntries += [PSCustomObject]@{
                Name  = $name
                Lines = $currentLines.ToArray()
            }
        }
    }

    for ($i = 0; $i -lt $lines.Count; $i++) {
        $line = $lines[$i]
        if (-not $inProxies) {
            if ($line -match '^proxies:\s*$') { $inProxies = $true }
            continue
        }
        if ([string]::IsNullOrWhiteSpace($line) -or $line -match '^\s*#') {
            continue
        }
        if ($line -match '^[A-Za-z0-9_-]+:') {
            break
        }
        if ($line -match '^(\s*)-\s') {
            $indent = $Matches[1].Length
            if ($itemIndent -lt 0) { $itemIndent = $indent }
            if ($indent -le $itemIndent) {
                Flush-Entry
                $currentLines.Clear()
                $currentLines.Add($line)
                if ($line -match '^\s*-\s*\{') {
                    Flush-Entry
                    $currentLines.Clear()
                }
                continue
            }
        }
        if ($currentLines.Count -gt 0) {
            $currentLines.Add($line)
        }
    }
    Flush-Entry
    return $script:parsedEntries
}

function Extract-NodeYaml {
    param(
        [string]$YamlPath,
        [string]$RequestedNode
    )
    $entries = Parse-ProxyEntries -YamlPath $YamlPath
    if ($entries.Count -eq 0) {
        throw "在 $YamlPath 中未解析到任何代理节点。"
    }

    $targetQuery = if ([string]::IsNullOrWhiteSpace($RequestedNode)) { "马来高倍家宽01 3x流量" } else { $RequestedNode.Trim() }
    $selected = $entries | Where-Object { $_.Name -eq $targetQuery } | Select-Object -First 1
    if (-not $selected) {
        $matches = @($entries | Where-Object { $_.Name -like "*$targetQuery*" })
        if ($matches.Count -eq 1) {
            $selected = $matches[0]
        } elseif ($matches.Count -gt 1) {
            # Prefer exact suffix match (e.g. flag emoji prefix + exact name)
            $suffix = @($matches | Where-Object { $_.Name.EndsWith($targetQuery) })
            if ($suffix.Count -eq 1) {
                $selected = $suffix[0]
            } else {
                $namesList = ($matches | ForEach-Object { "  - $($_.Name)" }) -join "`n"
                throw "匹配到多个节点，请用 -Node 指定完整名称：`n$namesList"
            }
        } else {
            throw "在 $YamlPath 中未找到节点「$targetQuery」。请通过 -Node 指定可用节点名。"
        }
    }

    # Resolve recursive dialer-proxy dependencies if any
    $byName = @{}
    foreach ($e in $entries) { $byName[$e.Name] = $e }
    $queue = New-Object System.Collections.Generic.Queue[string]
    $visited = New-Object System.Collections.Generic.HashSet[string]
    $collected = New-Object System.Collections.Generic.List[object]

    $queue.Enqueue($selected.Name)
    while ($queue.Count -gt 0) {
        $curName = $queue.Dequeue()
        if (-not $visited.Add($curName)) { continue }
        $entry = $byName[$curName]
        if (-not $entry) { continue }
        $collected.Add($entry)
        foreach ($l in $entry.Lines) {
            if ($l -match 'dialer-proxy\s*:\s*[''"]?([^,''"}\r\n]+)[''"]?') {
                $dep = $Matches[1].Trim()
                if ($dep -and $byName.ContainsKey($dep)) {
                    $queue.Enqueue($dep)
                }
            }
        }
    }

    $sb = New-Object System.Text.StringBuilder
    foreach ($entry in $collected) {
        $first = $entry.Lines[0]
        $prefixTrim = if ($first -match '^(\s*)-') { $Matches[1].Length } else { 0 }
        foreach ($l in $entry.Lines) {
            if ([string]::IsNullOrWhiteSpace($l)) { continue }
            $trimmed = if ($l.Length -ge $prefixTrim -and $l.Substring(0, $prefixTrim).Trim() -eq "") {
                $l.Substring($prefixTrim)
            } else {
                $l
            }
            [void]$sb.AppendLine("  " + $trimmed)
        }
    }

    return [PSCustomObject]@{
        NodeName = $selected.Name
        Yaml     = $sb.ToString()
    }
}

function Test-MihomoNodeConfig {
    param(
        [string]$CoreExe,
        [string]$NodeName,
        [string]$NodeBlockYaml,
        [int]$Port
    )
    $stage = Join-Path $env:TEMP ("app-proxy-guard-validate-" + [Guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Force -Path $stage | Out-Null
    try {
        $quotedNode = '"' + ($NodeName.Replace('\', '\\').Replace('"', '\"')) + '"'
        $testYaml = @"
log-level: error
ipv6: false
allow-lan: false
mode: rule
listeners:
  - name: dedicated-http
    type: http
    port: $Port
    listen: 127.0.0.1
    proxy: $quotedNode
proxies:
$($NodeBlockYaml.TrimEnd())
rules:
  - MATCH,REJECT
"@
        $cfgFile = Join-Path $stage "test.yaml"
        Write-Utf8NoBom -Path $cfgFile -Text $testYaml
        $out = & $CoreExe -t -d $stage -f $cfgFile 2>&1
        if ($LASTEXITCODE -ne 0) {
            throw "mihomo 配置校验失败：`n$($out -join "`n")"
        }
    } finally {
        Remove-Item -Recurse -Force $stage -ErrorAction SilentlyContinue
    }
}

function Stop-Monitor {
    if (Test-Path $MonitorExe) {
        try { & $MonitorExe --stop 2>&1 | Out-Null } catch {}
    }
    for ($i = 0; $i -lt 30; $i++) {
        $procs = Get-Process -Name "RouteMonitor" -ErrorAction SilentlyContinue
        if (-not $procs) { return }
        Start-Sleep -Milliseconds 100
    }
    Get-Process -Name "RouteMonitor" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 200
}

function Stop-Guard {
    if (Test-Path $GuardExe) {
        try { & $GuardExe --stop 2>&1 | Out-Null } catch {}
    }
    for ($i = 0; $i -lt 30; $i++) {
        $procs = Get-Process -Name "TunnelGuard" -ErrorAction SilentlyContinue
        if (-not $procs) { break }
        Start-Sleep -Milliseconds 100
    }
    Get-Process -Name "TunnelGuard" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    # Wait for relay ports to finish releasing Listen sockets before restarting
    $cfg = Read-JsonFile $MonitorJson
    $portsToCheck = @()
    $portsToCheck += if ($cfg -and $cfg.relayPort) { [int]$cfg.relayPort } else { 17924 }
    if ($cfg -and $cfg.vmRelayEnabled) {
        $portsToCheck += if ($cfg.vmRelayPort) { [int]$cfg.vmRelayPort } else { 17926 }
    }
    for ($i = 0; $i -lt 25; $i++) {
        $busy = Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue | Where-Object { $portsToCheck -contains $_.LocalPort }
        if (-not $busy) { break }
        Start-Sleep -Milliseconds 150
    }
    Start-Sleep -Milliseconds 200
}

function Start-GuardAndWait {
    param([double]$StartedAt)
    Start-Process -FilePath $GuardExe -WindowStyle Hidden
    for ($i = 0; $i -lt 100; $i++) {
        $rec = Read-JsonFile $StatusJson
        if ($rec -and $rec.observedAt -ge $StartedAt -and $rec.state -eq "ready") {
            return $rec
        }
        Start-Sleep -Milliseconds 200
    }
    return (Read-JsonFile $StatusJson)
}

function Start-MonitorApp {
    Start-Process -FilePath $MonitorExe -WindowStyle Hidden
}

function Export-MonitorOutput {
    New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
    Copy-Item -Path $MonitorExe -Destination (Join-Path $OutputDir "代理监控.exe") -Force
}

function Get-AntigravityShortcuts {
    $paths = @(
        (Join-Path $env:USERPROFILE "Desktop\Antigravity.lnk"),
        (Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs\Antigravity.lnk"),
        (Join-Path $env:APPDATA "Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar\Antigravity.lnk")
    )
    return @($paths | Where-Object { Test-Path $_ })
}

function Update-ShortcutToLauncher {
    param([string]$LnkPath, [string]$RealAppPath)
    $sh = New-Object -ComObject WScript.Shell
    $sc = $sh.CreateShortcut($LnkPath)
    $sc.TargetPath = $LauncherExe
    $sc.Arguments = ""
    $sc.WorkingDirectory = $BinDir
    $sc.IconLocation = "$RealAppPath,0"
    $sc.Save()
}

function Do-Status {
    $cfg = Read-JsonFile $MonitorJson
    $rec = Read-JsonFile $StatusJson
    $guardProc = Get-Process -Name "TunnelGuard" -ErrorAction SilentlyContinue
    $monProc = Get-Process -Name "RouteMonitor" -ErrorAction SilentlyContinue
    Write-Host "Root       : $Root"
    Write-Host "Guard      : $(if ($guardProc) { 'Running (PID ' + ($guardProc.Id -join ',') + ')' } else { 'Stopped' })"
    Write-Host "Monitor    : $(if ($monProc) { 'Running (PID ' + ($monProc.Id -join ',') + ')' } else { 'Stopped' })"
    if ($cfg) {
        Write-Host "Node       : $($cfg.node)"
        Write-Host "Country    : $($cfg.country) (pinIP=$($cfg.pinIP))"
        Write-Host "Ports      : relay=$($cfg.relayPort) -> upstream=$($cfg.port)"
    }
    if ($rec) {
        Write-Host "State      : $($rec.state) | Country=$($rec.country) | Uplink=$($rec.interface)"
    }
}

function Do-UpdateMonitor {
    if (-not (Test-Path $MonitorJson)) {
        throw "未找到现有的安装配置 ($MonitorJson)，请先运行安装。"
    }
    Ensure-Built
    New-Item -ItemType Directory -Force -Path $BinDir | Out-Null
    Stop-Monitor
    Copy-Item -Path (Join-Path $BuildDir "RouteMonitor.exe") -Destination $MonitorExe -Force
    Export-MonitorOutput
    Start-MonitorApp
    Write-Host "代理监控已更新。"
}

function Do-UpdateLauncher {
    if (-not (Test-Path $MonitorJson)) {
        throw "未找到现有的安装配置 ($MonitorJson)，请先运行安装。"
    }
    Ensure-Built
    New-Item -ItemType Directory -Force -Path $BinDir | Out-Null
    Copy-Item -Path (Join-Path $BuildDir "AntigravityLauncher.exe") -Destination $LauncherExe -Force
    Write-Host "Antigravity 保护启动器已更新。"
}

function Do-UpdateGuard {
    $cfg = Read-JsonFile $MonitorJson
    if (-not $cfg) {
        throw "未找到现有的专用线路配置 ($MonitorJson)，无法更新守护服务。"
    }
    Ensure-Built
    New-Item -ItemType Directory -Force -Path $BinDir | Out-Null

    $nodeName = if (-not [string]::IsNullOrWhiteSpace($Node)) { $Node } else { $cfg.node }
    $countryCode = if (-not [string]::IsNullOrWhiteSpace($Country)) { $Country.ToUpperInvariant() } elseif ($cfg.country) { $cfg.country } else { "MY" }
    $pinFlag = if ($null -ne $PinIP) { [bool]$PinIP } elseif ($null -ne $cfg.pinIP) { [bool]$cfg.pinIP } else { $false }
    $iface = if (-not [string]::IsNullOrWhiteSpace($Interface)) { $Interface } elseif ($cfg.interface) { $cfg.interface } else { "auto" }
    $core = if (-not [string]::IsNullOrWhiteSpace($CorePath)) { Find-MihomoCore $CorePath } elseif ($cfg.corePath -and (Test-Path $cfg.corePath)) { $cfg.corePath } else { Find-MihomoCore "" }
    $clashCfg = if (-not [string]::IsNullOrWhiteSpace($ClashConfig)) { Find-ClashConfig $ClashConfig } elseif ($cfg.clashConfigPath -and (Test-Path $cfg.clashConfigPath)) { $cfg.clashConfigPath } else { $null }

    if ($SyncNode -or -not [string]::IsNullOrWhiteSpace($Node) -or -not (Test-Path $NodeYaml)) {
        if (-not $clashCfg) { $clashCfg = Find-ClashConfig "" }
        $extracted = Extract-NodeYaml -YamlPath $clashCfg -RequestedNode $nodeName
        $nodeName = $extracted.NodeName
        Test-MihomoNodeConfig -CoreExe $core -NodeName $nodeName -NodeBlockYaml $extracted.Yaml -Port $cfg.port
        Write-Utf8NoBom -Path $NodeYaml -Text $extracted.Yaml
    }

    $updated = [ordered]@{
        node            = $nodeName
        interface       = $iface
        gateway         = if ($cfg.gateway) { $cfg.gateway } else { "127.0.0.1" }
        port            = if ($UpstreamPort -gt 0) { $UpstreamPort } elseif ($cfg.port) { [int]$cfg.port } else { 17925 }
        relayPort       = if ($RelayPort -gt 0) { $RelayPort } elseif ($cfg.relayPort) { [int]$cfg.relayPort } else { 17924 }
        pinIP           = $pinFlag
        country         = $countryCode
        corePath        = $core
        appId           = if ($cfg.appId) { $cfg.appId } else { "com.google.antigravity" }
        appName         = if ($cfg.appName) { $cfg.appName } else { "Antigravity" }
        appPath         = if (-not [string]::IsNullOrWhiteSpace($AppPath)) { Find-AntigravityExe $AppPath } else { $cfg.appPath }
        callbackScheme  = if ($cfg.callbackScheme) { $cfg.callbackScheme } else { "antigravity" }
        clashConfigPath = $clashCfg
        vmRelayEnabled  = if ($null -ne $cfg.vmRelayEnabled) { [bool]$cfg.vmRelayEnabled } else { $false }
        vmRelayHost     = if ($cfg.vmRelayHost) { $cfg.vmRelayHost } else { "172.29.99.1" }
        vmRelayPort     = if ($cfg.vmRelayPort) { [int]$cfg.vmRelayPort } else { 17926 }
        vmSwitchName    = if ($cfg.vmSwitchName) { $cfg.vmSwitchName } else { "ProxyGuard Switch" }
        vmName          = if ($cfg.vmName) { $cfg.vmName } else { "Hyper-V" }
    }
    Write-Utf8NoBom -Path $MonitorJson -Text (($updated | ConvertTo-Json -Depth 5) + "`n")
    if (-not $pinFlag) {
        foreach ($f in @("pinned-ip.json", "accept-ip.json")) {
            $p = Join-Path $Root $f
            if (Test-Path $p) { Remove-Item -Force $p }
        }
    }

    $restartedAt = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds() / 1000.0
    Stop-Guard
    Copy-Item -Path (Join-Path $BuildDir "TunnelGuard.exe") -Destination $GuardExe -Force
    $rec = Start-GuardAndWait -StartedAt $restartedAt
    if ($rec -and $rec.state -eq "ready") {
        Write-Host "专用线路守护已更新并恢复就绪（地区：$($rec.country)，物理出口网卡：$($rec.interface)）。"
    } else {
        Write-Host "专用线路守护已重启，当前状态：$(if ($rec) { $rec.state } else { 'starting' })，请通过代理监控确认。"
    }
}

function Do-Restore {
    Stop-Guard
    Stop-Monitor
    if (Test-Path $MonitorExe) {
        try { & $MonitorExe --unregister-login 2>&1 | Out-Null } catch {}
    } else {
        Remove-ItemProperty -Path "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run" -Name "AppProxyGuard" -ErrorAction SilentlyContinue
    }

    $saved = Read-JsonFile $StateJson
    if ($saved -and $saved.backup) {
        $backupDir = Join-Path $Root $saved.backup
        if (Test-Path $backupDir) {
            if ($saved.shortcuts) {
                foreach ($item in $saved.shortcuts) {
                    $bakFile = Join-Path $backupDir $item.backupFile
                    if (Test-Path $bakFile) {
                        Copy-Item -Path $bakFile -Destination $item.originalPath -Force
                    }
                }
            }
            if ($null -ne $saved.protocolCommand) {
                if ([string]::IsNullOrEmpty($saved.protocolCommand)) {
                    Remove-Item -Path "HKCU:\Software\Classes\antigravity" -Recurse -Force -ErrorAction SilentlyContinue
                } else {
                    [Microsoft.Win32.Registry]::SetValue("HKEY_CURRENT_USER\Software\Classes\antigravity\shell\open\command", "", $saved.protocolCommand)
                }
            }
        }
    }

    foreach ($f in @("guard-status.json", "accept-ip.json", "pinned-ip.json", "proxy.runtime.yaml", "install-state.json")) {
        $p = Join-Path $Root $f
        if (Test-Path $p) { Remove-Item -Force $p -ErrorAction SilentlyContinue }
    }
    Write-Host "已恢复 Antigravity 原来的启动方式并停止守护服务。"
}

function Do-Install {
    Ensure-Built

    $realApp = Find-AntigravityExe $AppPath
    $core = Find-MihomoCore $CorePath
    $clashCfg = Find-ClashConfig $ClashConfig
    $existing = Read-JsonFile $MonitorJson

    $reqNode = if (-not [string]::IsNullOrWhiteSpace($Node)) { $Node } elseif ($existing -and $existing.node) { $existing.node } else { "马来高倍家宽01 3x流量" }
    $countryCode = if (-not [string]::IsNullOrWhiteSpace($Country)) { $Country.ToUpperInvariant() } elseif ($existing -and $existing.country) { $existing.country } else { "MY" }
    $pinFlag = if ($null -ne $PinIP) { [bool]$PinIP } else { $false }
    $iface = if (-not [string]::IsNullOrWhiteSpace($Interface)) { $Interface } else { "auto" }
    $upPort = if ($UpstreamPort -gt 0) { $UpstreamPort } else { 17925 }
    $relPort = if ($RelayPort -gt 0) { $RelayPort } else { 17924 }

    $extracted = Extract-NodeYaml -YamlPath $clashCfg -RequestedNode $reqNode
    Write-Host "专用节点：$($extracted.NodeName) (期望地区：$countryCode)"
    Test-MihomoNodeConfig -CoreExe $core -NodeName $extracted.NodeName -NodeBlockYaml $extracted.Yaml -Port $upPort

    New-Item -ItemType Directory -Force -Path $Root, $BinDir | Out-Null
    Set-PrivateAcl -Path $Root

    # Backup original shortcuts & URL protocol only if not already backed up by an active installation
    $existingState = Read-JsonFile $StateJson
    if (-not $existingState) {
        $backupName = "Backup-" + (Get-Date -Format "yyyyMMdd-HHmmss")
        $backupDir = Join-Path $Root $backupName
        New-Item -ItemType Directory -Force -Path $backupDir | Out-Null

        $shortcutRecords = @()
        $idx = 0
        foreach ($lnk in (Get-AntigravityShortcuts)) {
            $idx++
            $bakFile = "shortcut-$idx.lnk"
            Copy-Item -Path $lnk -Destination (Join-Path $backupDir $bakFile) -Force
            $shortcutRecords += [ordered]@{
                originalPath = $lnk
                backupFile   = $bakFile
            }
        }

        $protoCmd = ""
        $regPath = "HKCU:\Software\Classes\antigravity\shell\open\command"
        if (Test-Path $regPath) {
            $protoCmd = (Get-ItemProperty -Path $regPath -ErrorAction SilentlyContinue).'(default)'
        }

        $stateObj = [ordered]@{
            backup          = $backupName
            shortcuts       = $shortcutRecords
            protocolCommand = $protoCmd
        }
        Write-Utf8NoBom -Path $StateJson -Text (($stateObj | ConvertTo-Json -Depth 5) + "`n")
    }

    Stop-Guard
    Stop-Monitor

    Copy-Item -Path (Join-Path $BuildDir "TunnelGuard.exe") -Destination $GuardExe -Force
    Copy-Item -Path (Join-Path $BuildDir "RouteMonitor.exe") -Destination $MonitorExe -Force
    Copy-Item -Path (Join-Path $BuildDir "AntigravityLauncher.exe") -Destination $LauncherExe -Force

    Write-Utf8NoBom -Path $NodeYaml -Text $extracted.Yaml

    $settings = [ordered]@{
        node            = $extracted.NodeName
        interface       = $iface
        gateway         = "127.0.0.1"
        port            = $upPort
        relayPort       = $relPort
        pinIP           = $pinFlag
        country         = $countryCode
        corePath        = $core
        appId           = "com.google.antigravity"
        appName         = "Antigravity"
        appPath         = $realApp
        callbackScheme  = "antigravity"
        clashConfigPath = $clashCfg
        vmRelayEnabled  = if ($existing -and $null -ne $existing.vmRelayEnabled) { [bool]$existing.vmRelayEnabled } else { $false }
        vmRelayHost     = if ($existing -and $existing.vmRelayHost) { $existing.vmRelayHost } else { "172.29.99.1" }
        vmRelayPort     = if ($existing -and $existing.vmRelayPort) { [int]$existing.vmRelayPort } else { 17926 }
        vmSwitchName    = if ($existing -and $existing.vmSwitchName) { $existing.vmSwitchName } else { "ProxyGuard Switch" }
        vmName          = if ($existing -and $existing.vmName) { $existing.vmName } else { "Hyper-V" }
    }
    Write-Utf8NoBom -Path $MonitorJson -Text (($settings | ConvertTo-Json -Depth 5) + "`n")

    # Point Desktop/Start Menu/Taskbar Antigravity shortcuts to AntigravityLauncher.exe
    foreach ($lnk in (Get-AntigravityShortcuts)) {
        Update-ShortcutToLauncher -LnkPath $lnk -RealAppPath $realApp
    }

    # Point antigravity:// URL protocol to AntigravityLauncher.exe
    if (Test-Path "HKCU:\Software\Classes\antigravity") {
        [Microsoft.Win32.Registry]::SetValue("HKEY_CURRENT_USER\Software\Classes\antigravity\shell\open\command", "", "`"$LauncherExe`" `"%1`"")
    }

    Export-MonitorOutput

    $startedAt = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds() / 1000.0
    $rec = Start-GuardAndWait -StartedAt $startedAt
    Start-MonitorApp

    Write-Host ""
    Write-Host "Antigravity 保护入口与代理监控已安装完成。"
    if ($rec -and $rec.state -eq "ready") {
        Write-Host "专用线路已就绪：地区 $($rec.country)，物理出口网卡 $($rec.interface)。"
    } else {
        Write-Host "专用线路状态：$(if ($rec) { $rec.state } else { 'starting' })，请在屏幕右侧盾牌面板确认。"
    }

    # Check if an unprotected Antigravity is currently running
    $agProcs = Get-CimInstance Win32_Process | Where-Object {
        $_.ExecutablePath -and ($_.ExecutablePath -ieq $realApp) -and ($_.CommandLine -notmatch '--type=')
    }
    if ($agProcs) {
        $unprotected = $agProcs | Where-Object { $_.CommandLine -notmatch "--proxy-server=http://127\.0\.0\.1:$relPort" }
        if ($unprotected) {
            Write-Host "提示：当前检测到正在运行的未受保护 Antigravity，可在右侧「代理监控」面板点击「保护重启」切换到专用代理。"
        }
    }
}

if ($Status) {
    Do-Status
} elseif ($Restore) {
    Do-Restore
} elseif ($UpdateMonitor) {
    Do-UpdateMonitor
} elseif ($UpdateLauncher) {
    Do-UpdateLauncher
} elseif ($UpdateGuard -or $SyncNode) {
    Do-UpdateGuard
} else {
    Do-Install
}
