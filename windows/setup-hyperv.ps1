# Configure isolated fail-closed Hyper-V VM proxy protection on Windows host.
# Creates a NO-NAT Internal Virtual Switch ("ProxyGuard Switch"), scopes a firewall rule
# to the host TunnelGuard VM relay, switches the target VM NIC, and prepares the guest bundle.
[CmdletBinding()]
param(
    [string]$VmName = "",
    [string]$SwitchName = "ProxyGuard Switch",
    [string]$HostIp = "172.29.99.1",
    [string]$VmIp = "172.29.99.10",
    [int]$PrefixLength = 24,
    [int]$VmRelayPort = 17926,
    [switch]$NoSwitchVm,
    [switch]$Restore,
    [switch]$Status,
    [switch]$SkipBuild,
    [switch]$ElevatedPhase,
    [string]$UserRoot = ""
)

$ErrorActionPreference = "Stop"

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$RepoRoot = Split-Path -Parent $ScriptDir
$Root = if (-not [string]::IsNullOrWhiteSpace($UserRoot)) {
    $UserRoot
} elseif (-not [string]::IsNullOrWhiteSpace($env:APP_PROXY_GUARD_ROOT)) {
    $env:APP_PROXY_GUARD_ROOT
} else {
    Join-Path $env:LOCALAPPDATA "AntigravityTunnel"
}
$BinDir = Join-Path $Root "bin"
$MonitorJson = Join-Path $Root "monitor.json"
$HyperVStateJson = Join-Path $Root "hyperv-state.json"
$GuestBundleDir = Join-Path $Root "vm-guest"
$FirewallRuleName = "AppProxyGuard-HyperV-Relay"
$GuardExe = Join-Path $BinDir "TunnelGuard.exe"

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

function Is-Administrator {
    $principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Write-GuestBundle {
    param([string]$CoreExe)
    New-Item -ItemType Directory -Force -Path $GuestBundleDir | Out-Null
    Copy-Item -Path $CoreExe -Destination (Join-Path $GuestBundleDir "mihomo.exe") -Force
    Copy-Item -Path (Join-Path $ScriptDir "vm-guest\install-vm-guest.ps1") -Destination (Join-Path $GuestBundleDir "install-vm-guest.ps1") -Force

    $installBat = @"
@echo off
powershell -ExecutionPolicy Bypass -File "%~dp0install-vm-guest.ps1" -HostIp $HostIp -HostPort $VmRelayPort -VmIp $VmIp -PrefixLength $PrefixLength
pause
"@
    $restoreBat = @"
@echo off
powershell -ExecutionPolicy Bypass -File "%~dp0install-vm-guest.ps1" -Restore
pause
"@
    [System.IO.File]::WriteAllText((Join-Path $GuestBundleDir "安装虚拟机代理.bat"), $installBat, [System.Text.Encoding]::GetEncoding(936))
    [System.IO.File]::WriteAllText((Join-Path $GuestBundleDir "恢复虚拟机网络.bat"), $restoreBat, [System.Text.Encoding]::GetEncoding(936))
}

function Update-MonitorJsonHyperV {
    param([bool]$Enabled, [string]$ResolvedVmName)
    $cfg = Read-JsonFile $MonitorJson
    if (-not $cfg) { throw "未找到 $MonitorJson，请先运行 .\windows\install.ps1 完成基础安装。" }
    $obj = [ordered]@{}
    foreach ($p in $cfg.PSObject.Properties) {
        $obj[$p.Name] = $p.Value
    }
    $obj["vmRelayEnabled"] = $Enabled
    $obj["vmRelayHost"] = $HostIp
    $obj["vmRelayPort"] = $VmRelayPort
    $obj["vmSwitchName"] = $SwitchName
    if (-not [string]::IsNullOrWhiteSpace($ResolvedVmName)) {
        $obj["vmName"] = $ResolvedVmName
    } elseif (-not $obj.Contains("vmName")) {
        $obj["vmName"] = "Hyper-V"
    }
    Write-Utf8NoBom -Path $MonitorJson -Text (($obj | ConvertTo-Json -Depth 5) + "`n")
}

function Invoke-ElevatedPhaseInstall {
    $resultFile = Join-Path $Root "hyperv-elevated-result.json"
    $subnet = ($HostIp -replace '\.\d+$', '.0') + "/$PrefixLength"

    # 1. Create NO-NAT Internal Switch
    $sw = Get-VMSwitch -Name $SwitchName -ErrorAction SilentlyContinue
    if (-not $sw) {
        Write-Host "创建无 NAT 内部虚拟交换机：$SwitchName ..."
        $sw = New-VMSwitch -Name $SwitchName -SwitchType Internal
    } elseif ($sw.SwitchType -ne "Internal") {
        throw "已存在同名交换机「$SwitchName」，但其类型为 $($sw.SwitchType) 而非 Internal，已中止。"
    }

    # Wait for host vEthernet adapter to appear
    $vNic = $null
    for ($i = 0; $i -lt 25; $i++) {
        $vNic = Get-NetAdapter -Name "vEthernet ($SwitchName)" -ErrorAction SilentlyContinue
        if ($vNic) { break }
        Start-Sleep -Milliseconds 300
    }
    if (-not $vNic) { throw "未找到宿主机虚拟网卡 vEthernet ($SwitchName)。" }

    # 2. Assign permanent static IP (NO gateway, NO NAT, NO ICS)
    $existingIp = Get-NetIPAddress -InterfaceIndex $vNic.ifIndex -AddressFamily IPv4 -ErrorAction SilentlyContinue | Where-Object { $_.IPAddress -eq $HostIp }
    if (-not $existingIp) {
        Remove-NetIPAddress -InterfaceIndex $vNic.ifIndex -AddressFamily IPv4 -Confirm:$false -ErrorAction SilentlyContinue
        Set-NetIPInterface -InterfaceIndex $vNic.ifIndex -Dhcp Disabled -ErrorAction SilentlyContinue
        New-NetIPAddress -InterfaceIndex $vNic.ifIndex -IPAddress $HostIp -PrefixLength $PrefixLength | Out-Null
    }
    # Ensure IP forwarding is strictly disabled on this isolated interface
    Set-NetIPInterface -InterfaceIndex $vNic.ifIndex -Forwarding Disabled -ErrorAction SilentlyContinue
    try { Set-NetConnectionProfile -InterfaceIndex $vNic.ifIndex -NetworkCategory Private -ErrorAction SilentlyContinue } catch {}

    # 3. Scoped inbound firewall rule: ONLY VM subnet -> HostIp:VmRelayPort -> TunnelGuard.exe
    Remove-NetFirewallRule -DisplayName $FirewallRuleName -ErrorAction SilentlyContinue
    New-NetFirewallRule `
        -DisplayName $FirewallRuleName `
        -Direction Inbound `
        -Action Allow `
        -Enabled True `
        -Protocol TCP `
        -LocalAddress $HostIp `
        -LocalPort $VmRelayPort `
        -RemoteAddress $subnet `
        -Program $GuardExe `
        -Profile Any | Out-Null

    # 4. Identify target VM and switch its network adapter to ProxyGuard Switch
    $targetVm = $null
    if (-not [string]::IsNullOrWhiteSpace($VmName)) {
        $targetVm = Get-VM -Name $VmName -ErrorAction Stop
    } else {
        $allVms = @(Get-VM -ErrorAction SilentlyContinue)
        if ($allVms.Count -eq 1) {
            $targetVm = $allVms[0]
        } elseif ($allVms.Count -gt 1) {
            $runningVms = @($allVms | Where-Object { $_.State -eq 'Running' })
            if ($runningVms.Count -eq 1) { $targetVm = $runningVms[0] }
        }
    }

    $copiedToGuest = $false
    $resolvedVmName = if ($targetVm) { $targetVm.Name } else { $VmName }

    if ($targetVm -and -not $NoSwitchVm) {
        $adapters = @(Get-VMNetworkAdapter -VMName $targetVm.Name)
        if (-not (Test-Path $HyperVStateJson)) {
            $bakAdapters = @()
            foreach ($a in $adapters) {
                $bakAdapters += [ordered]@{
                    adapterName = $a.Name
                    switchName  = $a.SwitchName
                }
            }
            $hvState = [ordered]@{
                vmName     = $targetVm.Name
                switchName = $SwitchName
                hostIp     = $HostIp
                vmRelayPort = $VmRelayPort
                adapters   = $bakAdapters
            }
            Write-Utf8NoBom -Path $HyperVStateJson -Text (($hvState | ConvertTo-Json -Depth 5) + "`n")
        }

        Write-Host "将虚拟机「$($targetVm.Name)」网卡切换至隔离交换机「$SwitchName」..."
        foreach ($a in $adapters) {
            Connect-VMNetworkAdapter -VMNetworkAdapter $a -SwitchName $SwitchName
        }

        # Enable Guest Service Interface & try copying guest setup bundle directly into VM C:\AppProxyGuardVM\
        try {
            $gsi = Get-VMIntegrationService -VMName $targetVm.Name | Where-Object { $_.Id -like "*6C09BB55-D683-4DA0-8931-C9BF705F6480*" -or $_.Name -match 'Guest Service|来宾服务' } | Select-Object -First 1
            if ($gsi -and -not $gsi.Enabled) {
                Enable-VMIntegrationService -VMIntegrationService $gsi -ErrorAction SilentlyContinue
                Start-Sleep -Seconds 2
            }
            if ($targetVm.State -eq 'Running') {
                foreach ($file in (Get-ChildItem -Path $GuestBundleDir -File)) {
                    Copy-VMFile -Name $targetVm.Name -SourcePath $file.FullName -DestinationPath ("C:\AppProxyGuardVM\" + $file.Name) -CreateFullPath -FileSource Host -Force -ErrorAction Stop
                }
                $copiedToGuest = $true
                Write-Host "已直接将虚拟机安装脚本复制到虚拟机内 C:\AppProxyGuardVM\ 目录！"
            }
        } catch {
            Write-Host "自动推送文件到虚拟机未生效（需在虚拟机内手动复制一次脚本目录）：$($_.Exception.Message)"
        }
    }

    $res = [ordered]@{
        ok            = $true
        vmName        = $resolvedVmName
        copiedToGuest = $copiedToGuest
    }
    Write-Utf8NoBom -Path $resultFile -Text (($res | ConvertTo-Json -Depth 4) + "`n")
}

function Invoke-ElevatedPhaseRestore {
    $hvState = Read-JsonFile $HyperVStateJson
    if ($hvState -and $hvState.vmName -and $hvState.adapters) {
        $vm = Get-VM -Name $hvState.vmName -ErrorAction SilentlyContinue
        if ($vm) {
            foreach ($savedAd in $hvState.adapters) {
                $ad = Get-VMNetworkAdapter -VMName $vm.Name | Where-Object { $_.Name -eq $savedAd.adapterName } | Select-Object -First 1
                if ($ad) {
                    if ([string]::IsNullOrWhiteSpace($savedAd.switchName)) {
                        Disconnect-VMNetworkAdapter -VMNetworkAdapter $ad -ErrorAction SilentlyContinue
                    } else {
                        Connect-VMNetworkAdapter -VMNetworkAdapter $ad -SwitchName $savedAd.switchName -ErrorAction SilentlyContinue
                    }
                }
            }
            Write-Host "已将虚拟机「$($vm.Name)」网卡恢复到原交换机。"
        }
    }

    Remove-NetFirewallRule -DisplayName $FirewallRuleName -ErrorAction SilentlyContinue
    $swName = if ($hvState -and $hvState.switchName) { $hvState.switchName } else { $SwitchName }
    $sw = Get-VMSwitch -Name $swName -ErrorAction SilentlyContinue
    if ($sw) {
        Remove-VMSwitch -VMSwitch $sw -Force -ErrorAction SilentlyContinue
        Write-Host "已移除隔离虚拟交换机：$swName"
    }
    if (Test-Path $HyperVStateJson) { Remove-Item -Force $HyperVStateJson -ErrorAction SilentlyContinue }
}

if ($ElevatedPhase) {
    if (-not (Is-Administrator)) { throw "ElevatedPhase 需要管理员权限运行。" }
    if ($Restore) {
        Invoke-ElevatedPhaseRestore
    } else {
        Invoke-ElevatedPhaseInstall
    }
    exit 0
}

if ($Status) {
    $cfg = Read-JsonFile $MonitorJson
    $vNic = Get-NetAdapter -Name "vEthernet ($SwitchName)" -ErrorAction SilentlyContinue
    $vIp = if ($vNic) { (Get-NetIPAddress -InterfaceIndex $vNic.ifIndex -AddressFamily IPv4 -ErrorAction SilentlyContinue | Select-Object -First 1).IPAddress } else { $null }
    $listen = Get-NetTCPConnection -State Listen -LocalPort $VmRelayPort -ErrorAction SilentlyContinue | Select-Object -First 1
    Write-Host "VM Relay Enabled : $(if ($cfg) { $cfg.vmRelayEnabled } else { 'unknown' })"
    Write-Host "Isolated Switch  : $(if ($vNic) { $vNic.Name + ' (' + $vNic.Status + ', IP=' + $vIp + ')' } else { 'Not created' })"
    Write-Host "VM Relay Port    : $(if ($listen) { $listen.LocalAddress + ':' + $listen.LocalPort + ' (PID ' + $listen.OwningProcess + ')' } else { 'Not listening' })"
    Write-Host "Guest Bundle     : $GuestBundleDir"
    exit 0
}

if ($Restore) {
    if (Is-Administrator) {
        Invoke-ElevatedPhaseRestore
    } else {
        $argList = @("-ExecutionPolicy", "Bypass", "-File", "`"$($MyInvocation.MyCommand.Path)`"",
                     "-ElevatedPhase", "-Restore", "-UserRoot", "`"$Root`"", "-SwitchName", "`"$SwitchName`"")
        $p = Start-Process -FilePath "powershell.exe" -ArgumentList $argList -Verb RunAs -PassThru -Wait
        if ($p.ExitCode -ne 0) { throw "管理员恢复阶段失败 (exit=$($p.ExitCode))。" }
    }
    if (Test-Path $MonitorJson) {
        Update-MonitorJsonHyperV -Enabled $false -ResolvedVmName ""
        & (Join-Path $ScriptDir "install.ps1") -UpdateGuard -SkipBuild
        & (Join-Path $ScriptDir "install.ps1") -UpdateMonitor -SkipBuild
    }
    Write-Host "宿主机 Hyper-V 隔离代理保护已恢复。请同时在 Win11 虚拟机内运行「恢复虚拟机网络.bat」。"
    exit 0
}

# Normal install flow:
# Phase 1 (non-admin): ensure latest binaries & prepare guest bundle
$cfg = Read-JsonFile $MonitorJson
if (-not $cfg) {
    throw "未找到基础安装配置 ($MonitorJson)，请先运行 .\windows\install.ps1。"
}
if (-not $SkipBuild) {
    & (Join-Path $ScriptDir "build.ps1")
}
Write-GuestBundle -CoreExe $cfg.corePath

# Phase 2 (admin via UAC): create NO-NAT switch, firewall rule, switch VM NIC, copy guest bundle
$resultFile = Join-Path $Root "hyperv-elevated-result.json"
Remove-Item -Force $resultFile -ErrorAction SilentlyContinue
if (Is-Administrator) {
    Invoke-ElevatedPhaseInstall
} else {
    Write-Host "即将请求一次管理员权限（UAC）以创建无 NAT 隔离虚拟交换机「$SwitchName」、配置防火墙并切换虚拟机网卡..."
    $argList = @(
        "-ExecutionPolicy", "Bypass",
        "-File", "`"$($MyInvocation.MyCommand.Path)`"",
        "-ElevatedPhase",
        "-UserRoot", "`"$Root`"",
        "-SwitchName", "`"$SwitchName`"",
        "-HostIp", $HostIp,
        "-VmIp", $VmIp,
        "-PrefixLength", $PrefixLength,
        "-VmRelayPort", $VmRelayPort
    )
    if (-not [string]::IsNullOrWhiteSpace($VmName)) { $argList += @("-VmName", "`"$VmName`"") }
    if ($NoSwitchVm) { $argList += "-NoSwitchVm" }
    $p = Start-Process -FilePath "powershell.exe" -ArgumentList $argList -Verb RunAs -PassThru -Wait
    if ($p.ExitCode -ne 0) {
        throw "管理员配置阶段失败或已取消 (exit=$($p.ExitCode))。"
    }
}

$elevRes = Read-JsonFile $resultFile
Remove-Item -Force $resultFile -ErrorAction SilentlyContinue
$resolvedName = if ($elevRes -and $elevRes.vmName) { $elevRes.vmName } elseif (-not [string]::IsNullOrWhiteSpace($VmName)) { $VmName } else { "Hyper-V" }

# Phase 3 (non-admin): enable VM relay in monitor.json and restart TunnelGuard + RouteMonitor at user level
Update-MonitorJsonHyperV -Enabled $true -ResolvedVmName $resolvedName
& (Join-Path $ScriptDir "install.ps1") -UpdateGuard -SkipBuild
& (Join-Path $ScriptDir "install.ps1") -UpdateMonitor -SkipBuild

Write-Host ""
Write-Host "================ 宿主机 Hyper-V 隔离保护已完成 ================"
Write-Host "隔离交换机：$SwitchName ($HostIp/$PrefixLength，无 NAT / 物理隔绝全局网络)"
Write-Host "守护中继  ：$HostIp`:$VmRelayPort（与代理监控同源 Fail-Closed，断网即强断）"
Write-Host "目标虚拟机：$resolvedName"
if ($elevRes -and $elevRes.copiedToGuest) {
    Write-Host ""
    Write-Host "下一步（在 Win11 虚拟机内只需操作一次）："
    Write-Host "  打开虚拟机里的 C:\AppProxyGuardVM\，双击运行「安装虚拟机代理.bat」即可启用全机透明代理并开机自启！"
} else {
    Write-Host ""
    Write-Host "下一步（在 Win11 虚拟机内只需操作一次）："
    Write-Host "  1. 将宿主机目录 $GuestBundleDir 复制到 Win11 虚拟机内（例如直接 Ctrl+C / Ctrl+V 或通过增强会话共享盘）；"
    Write-Host "  2. 在虚拟机内双击运行「安装虚拟机代理.bat」即可启用全机透明代理并开机自启！"
}
