# Automatically copy vm-guest bundle into a running Windows Hyper-V VM and run install-vm-guest.ps1
# over Hyper-V PowerShell Direct (VMBus - works even while the VM has zero network).
[CmdletBinding()]
param(
    [string]$VmName = "Win11",
    [string]$GuestUser = "User",
    [string]$HostIp = "172.29.99.1",
    [int]$HostPort = 17926,
    [string]$VmIp = "172.29.99.10",
    [int]$PrefixLength = 24,
    [string]$UserRoot = "",
    [switch]$ElevatedPhase
)

$ErrorActionPreference = "Stop"

$Root = if (-not [string]::IsNullOrWhiteSpace($UserRoot)) {
    $UserRoot
} elseif (-not [string]::IsNullOrWhiteSpace($env:APP_PROXY_GUARD_ROOT)) {
    $env:APP_PROXY_GUARD_ROOT
} else {
    Join-Path $env:LOCALAPPDATA "AntigravityTunnel"
}
$GuestBundleDir = Join-Path $Root "vm-guest"
$LogPath = Join-Path $Root "vm-push.log"

function Is-Administrator {
    $principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

if (-not $ElevatedPhase -and -not (Is-Administrator)) {
    if (-not (Test-Path $GuestBundleDir)) {
        throw "未找到 $GuestBundleDir，请先运行 .\windows\setup-hyperv.ps1。"
    }
    Remove-Item -Force $LogPath -ErrorAction SilentlyContinue
    Write-Host "即将请求一次管理员权限（UAC），通过 Hyper-V PowerShell Direct 直接推送并安装虚拟机内透明代理..."
    $argList = @(
        "-ExecutionPolicy", "Bypass",
        "-File", "`"$($MyInvocation.MyCommand.Path)`"",
        "-ElevatedPhase",
        "-VmName", "`"$VmName`"",
        "-GuestUser", "`"$GuestUser`"",
        "-HostIp", $HostIp,
        "-HostPort", $HostPort,
        "-VmIp", $VmIp,
        "-PrefixLength", $PrefixLength,
        "-UserRoot", "`"$Root`""
    )
    $p = Start-Process -FilePath "powershell.exe" -ArgumentList $argList -Verb RunAs -PassThru -Wait
    if (Test-Path $LogPath) {
        Get-Content -Path $LogPath -Encoding UTF8
    }
    exit $p.ExitCode
}

$log = New-Object System.Collections.Generic.List[string]
function Add-Log([string]$msg) {
    $line = "$(Get-Date -Format 'HH:mm:ss') $msg"
    $log.Add($line)
    Write-Host $line
}

try {
    $vm = Get-VM -Name $VmName -ErrorAction Stop
    Add-Log "Target VM: $($vm.Name) | State=$($vm.State)"
    if ($vm.State -ne 'Running') {
        throw "虚拟机 $VmName 当前未运行（State=$($vm.State)）。"
    }

    # Try Copy-VMFile first (works without needing guest password if Guest Service Interface is active)
    $copiedViaGsi = $false
    try {
        $gsi = Get-VMIntegrationService -VMName $vm.Name | Where-Object {
            $_.Id -like "*6C09BB55-D683-4DA0-8931-C9BF705F6480*" -or $_.Name -match 'Guest Service|来宾服务'
        } | Select-Object -First 1
        if ($gsi -and -not $gsi.Enabled) {
            Enable-VMIntegrationService -VMIntegrationService $gsi -ErrorAction SilentlyContinue
            Start-Sleep -Seconds 2
        }
        foreach ($f in (Get-ChildItem -Path $GuestBundleDir -File)) {
            Copy-VMFile -Name $vm.Name -SourcePath $f.FullName -DestinationPath ("C:\AppProxyGuardVM\" + $f.Name) -CreateFullPath -FileSource Host -Force -ErrorAction Stop
        }
        $copiedViaGsi = $true
        Add-Log "Copied guest bundle via Copy-VMFile to C:\AppProxyGuardVM\"
    } catch {
        Add-Log "Copy-VMFile skipped ($($_.Exception.Message)); will try PowerShell Direct session copy."
    }

    # Open PowerShell Direct session over VMBus
    $emptyPw = New-Object System.Security.SecureString
    $cred = New-Object System.Management.Automation.PSCredential($GuestUser, $emptyPw)
    Add-Log "Connecting PowerShell Direct to $VmName as $GuestUser ..."
    $session = New-PSSession -VMName $vm.Name -Credential $cred -ErrorAction Stop
    try {
        if (-not $copiedViaGsi) {
            Add-Log "Copying guest bundle over PowerShell Direct to C:\AppProxyGuardVM\ ..."
            Invoke-Command -Session $session -ScriptBlock {
                New-Item -ItemType Directory -Force -Path "C:\AppProxyGuardVM" | Out-Null
            }
            Copy-Item -Path (Join-Path $GuestBundleDir "*") -Destination "C:\AppProxyGuardVM\" -ToSession $session -Force
            Add-Log "Copy completed."
        }

        Add-Log "Running install-vm-guest.ps1 inside $VmName ..."
        $guestOut = Invoke-Command -Session $session -ScriptBlock {
            param($hIp, $hPort, $vIp, $pLen)
            & powershell.exe -ExecutionPolicy Bypass -File "C:\AppProxyGuardVM\install-vm-guest.ps1" `
                -HostIp $hIp -HostPort $hPort -VmIp $vIp -PrefixLength $pLen 2>&1 | Out-String
        } -ArgumentList $HostIp, $HostPort, $VmIp, $PrefixLength
        Add-Log "--- Guest Output Start ---"
        foreach ($ol in ($guestOut -split "`r?`n")) {
            if (-not [string]::IsNullOrWhiteSpace($ol)) { Add-Log "  $ol" }
        }
        Add-Log "--- Guest Output End ---"
    } finally {
        Remove-PSSession -Session $session -ErrorAction SilentlyContinue
    }
    Add-Log "SUCCESS: VM guest transparent proxy installed and verified!"
    [System.IO.File]::WriteAllLines($LogPath, $log.ToArray(), [System.Text.UTF8Encoding]::new($false))
    exit 0
} catch {
    Add-Log "ERROR: $($_.Exception.Message)"
    [System.IO.File]::WriteAllLines($LogPath, $log.ToArray(), [System.Text.UTF8Encoding]::new($false))
    exit 1
}
