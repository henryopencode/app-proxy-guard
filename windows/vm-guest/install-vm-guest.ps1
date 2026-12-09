# Run INSIDE the Windows Hyper-V VM (Administrator).
# Configures the VM's isolated NIC on ProxyGuard Switch and installs a fail-closed
# full-VM transparent TUN forwarder pointing exclusively to the host TunnelGuard relay.
[CmdletBinding()]
param(
    [string]$HostIp = "172.29.99.1",
    [int]$HostPort = 17926,
    [string]$VmIp = "172.29.99.10",
    [int]$PrefixLength = 24,
    [switch]$Restore
)

$ErrorActionPreference = "Stop"

# Auto-elevate if not Administrator
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    $argList = @("-ExecutionPolicy", "Bypass", "-File", "`"$($MyInvocation.MyCommand.Path)`"",
                 "-HostIp", $HostIp, "-HostPort", $HostPort, "-VmIp", $VmIp, "-PrefixLength", $PrefixLength)
    if ($Restore) { $argList += "-Restore" }
    Start-Process -FilePath "powershell.exe" -ArgumentList $argList -Verb RunAs -Wait
    exit $LASTEXITCODE
}

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$InstallDir = "C:\ProgramData\AppProxyGuardVM"
$TaskName = "AppProxyGuardVmTunnel"
$CoreDest = Join-Path $InstallDir "mihomo.exe"
$ConfigDest = Join-Path $InstallDir "vm-tun.yaml"

function Find-VmAdapter {
    $ad = Get-NetAdapter | Where-Object {
        $_.Status -ne 'Not Present' -and
        $_.Name -notmatch 'ProxyGuardVM|Meta|Wintun|Loopback' -and
        ($_.InterfaceDescription -match 'Hyper-V' -or $_.InterfaceDescription -match 'Ethernet')
    } | Sort-Object -Property @{Expression={$_.InterfaceDescription -match 'Hyper-V'}; Descending=$true}, InterfaceIndex | Select-Object -First 1
    if (-not $ad) {
        throw "未找到虚拟机以太网卡，请确认虚拟机已连接虚拟交换机。"
    }
    return $ad
}

function Stop-VmTunnel {
    try { Stop-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue } catch {}
    Get-Process -Name "mihomo" -ErrorAction SilentlyContinue | Where-Object {
        $_.Path -and ($_.Path -ieq $CoreDest)
    } | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 400
}

if ($Restore) {
    Write-Host "正在移除虚拟机代理转发并恢复自动获取 IP (DHCP)..."
    Stop-VmTunnel
    Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false -ErrorAction SilentlyContinue
    $ad = Find-VmAdapter
    Remove-NetIPAddress -InterfaceIndex $ad.ifIndex -AddressFamily IPv4 -Confirm:$false -ErrorAction SilentlyContinue
    Remove-NetRoute -InterfaceIndex $ad.ifIndex -AddressFamily IPv4 -Confirm:$false -ErrorAction SilentlyContinue
    Set-NetIPInterface -InterfaceIndex $ad.ifIndex -Dhcp Enabled -ErrorAction SilentlyContinue
    Set-DnsClientServerAddress -InterfaceIndex $ad.ifIndex -ResetServerAddresses -ErrorAction SilentlyContinue
    Enable-NetAdapterBinding -Name $ad.Name -ComponentID ms_tcpip6 -ErrorAction SilentlyContinue
    Remove-Item -Recurse -Force $InstallDir -ErrorAction SilentlyContinue
    Write-Host "已恢复虚拟机默认网络配置（请同时在宿主机将虚拟机网卡切回原交换机）。"
    exit 0
}

$coreSrc = Join-Path $ScriptDir "mihomo.exe"
if (-not (Test-Path $coreSrc)) {
    throw "未找到 $coreSrc，请先从宿主机复制完整的 vm-guest 目录。"
}

$adapter = Find-VmAdapter
Write-Host "检测到虚拟机网卡：$($adapter.Name) ($($adapter.InterfaceDescription))"

# 1. Configure static IP on isolated ProxyGuard Switch (NO default gateway => zero leak path)
Write-Host "配置隔离网段静态 IP：$VmIp/$PrefixLength（无默认网关）..."
Disable-NetAdapterBinding -Name $adapter.Name -ComponentID ms_tcpip6 -ErrorAction SilentlyContinue
Remove-NetIPAddress -InterfaceIndex $adapter.ifIndex -AddressFamily IPv4 -Confirm:$false -ErrorAction SilentlyContinue
Remove-NetRoute -InterfaceIndex $adapter.ifIndex -AddressFamily IPv4 -DestinationPrefix "0.0.0.0/0" -Confirm:$false -ErrorAction SilentlyContinue
Set-NetIPInterface -InterfaceIndex $adapter.ifIndex -Dhcp Disabled -ErrorAction SilentlyContinue
New-NetIPAddress -InterfaceIndex $adapter.ifIndex -IPAddress $VmIp -PrefixLength $PrefixLength -ErrorAction Stop | Out-Null
# Point DNS to TUN fake-ip listener so Windows always dispatches DNS to port 53
Set-DnsClientServerAddress -InterfaceIndex $adapter.ifIndex -ServerAddresses @("198.18.0.1")

# Verify TCP reachability to host TunnelGuard relay
Write-Host "检查宿主机守护中继 ${HostIp}:${HostPort}..."
$tcp = New-Object System.Net.Sockets.TcpClient
try {
    $ar = $tcp.BeginConnect($HostIp, $HostPort, $null, $null)
    if ($ar.AsyncWaitHandle.WaitOne(3000, $false) -and $tcp.Connected) {
        Write-Host "  宿主机守护中继连通正常。"
    } else {
        Write-Warning "暂时无法连接到宿主机 ${HostIp}:${HostPort}，请确认宿主机已运行 setup-hyperv.ps1 且代理监控处于就绪状态。"
    }
} catch {
    Write-Warning "宿主机连通性测试异常：$($_.Exception.Message)"
} finally {
    try { $tcp.Close() } catch {}
}

# 2. Install mihomo core & fail-closed full-VM TUN config
Stop-VmTunnel
New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
Copy-Item -Path $coreSrc -Destination $CoreDest -Force

$quotedIface = '"' + ($adapter.Name.Replace('\', '\\').Replace('"', '\"')) + '"'
$subnetPrefix = ($HostIp -replace '\.\d+$', '.0') + "/$PrefixLength"

$yaml = @"
# Auto-generated by AppProxyGuard (Hyper-V Full-VM Transparent Mode)
# All VM traffic goes exclusively through Host TunnelGuard ($HostIp`:$HostPort).
# Because ProxyGuard Switch has NO NAT and NO default gateway, any proxy drop disconnects the VM immediately.
log-level: warning
ipv6: false
allow-lan: false
mode: rule
interface-name: $quotedIface

tun:
  enable: true
  device: ProxyGuardVM
  stack: gvisor
  auto-route: true
  strict-route: true
  auto-detect-interface: false
  route-exclude-address:
    - $subnetPrefix
  dns-hijack:
    - any:53
    - tcp://any:53
  inet4-address:
    - 198.18.0.1/30

sniffer:
  enable: true
  sniff:
    HTTP:
      ports: [80, 8080-8880]
      override-destination: true
    TLS:
      ports: [443, 8443]
  skip-domain:
    - Mijia Cloud
    - +.push.apple.com

dns:
  enable: true
  ipv6: false
  listen: 0.0.0.0:53
  enhanced-mode: fake-ip
  fake-ip-range: 198.18.0.1/16
  nameserver:
    - https://1.1.1.1/dns-query#host-guard
    - https://8.8.8.8/dns-query#host-guard

proxies:
  - name: host-guard
    type: socks5
    server: $HostIp
    port: $HostPort
    udp: false

rules:
  - IP-CIDR,$subnetPrefix,DIRECT,no-resolve
  - NETWORK,UDP,REJECT
  - MATCH,host-guard
"@

[System.IO.File]::WriteAllText($ConfigDest, $yaml, [System.Text.UTF8Encoding]::new($false))

# Validate config before registering startup task
Write-Host "校验虚拟机 TUN 配置..."
$valOut = & $CoreDest -t -d $InstallDir -f $ConfigDest 2>&1
if ($LASTEXITCODE -ne 0) {
    throw "vm-tun.yaml 校验失败：`n$($valOut -join "`n")"
}

# 3. Register SYSTEM startup task so transparent proxy runs automatically on every VM boot
Write-Host "注册开机自启守护任务 ($TaskName)..."
Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false -ErrorAction SilentlyContinue
$action = New-ScheduledTaskAction -Execute $CoreDest -Argument "-d `"$InstallDir`" -f `"$ConfigDest`"" -WorkingDirectory $InstallDir
$trigger = New-ScheduledTaskTrigger -AtStartup
$principalObj = New-ScheduledTaskPrincipal -UserId "NT AUTHORITY\SYSTEM" -LogonType ServiceAccount -RunLevel Highest
$settings = New-ScheduledTaskSettingsSet `
    -AllowStartIfOnBatteries `
    -DontStopIfGoingOnBatteries `
    -StartWhenAvailable `
    -ExecutionTimeLimit ([TimeSpan]::Zero) `
    -RestartCount 999 `
    -RestartInterval (New-TimeSpan -Minutes 1) `
    -MultipleInstances IgnoreNew

Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger $trigger -Principal $principalObj -Settings $settings -Force | Out-Null
Start-ScheduledTask -TaskName $TaskName

Write-Host "等待透明隧道就绪并验证出口..."
Start-Sleep -Seconds 3
$trace = curl.exe -sS --max-time 8 "https://www.cloudflare.com/cdn-cgi/trace" 2>&1
if ($LASTEXITCODE -eq 0) {
    $summary = ($trace -split "`n" | Where-Object { $_ -match '^(ip|loc|colo)=' }) -join " | "
    Write-Host "虚拟机全机透明代理已生效！当前出口：$summary"
} else {
    Write-Warning "出口探测暂未通过（$trace）。请确认宿主机代理监控为「保护已就绪」后再重试。"
}
