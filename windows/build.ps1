# Build native Windows binaries using the built-in .NET Framework 4.x C# compiler.
[CmdletBinding()]
param(
    [string]$OutDir = ""
)

$ErrorActionPreference = "Stop"

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$RepoRoot = Split-Path -Parent $ScriptDir
$SrcDir = Join-Path $ScriptDir "src"
if ([string]::IsNullOrWhiteSpace($OutDir)) {
    $OutDir = Join-Path $RepoRoot "build\windows"
}

$FrameworkDir = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319"
$Csc = Join-Path $FrameworkDir "csc.exe"
$WpfDir = Join-Path $FrameworkDir "WPF"

if (-not (Test-Path $Csc)) {
    throw "未找到 .NET Framework 4.x 编译器 ($Csc)。"
}

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

function Invoke-Csc {
    param(
        [string]$Name,
        [string]$Target,
        [string[]]$Sources,
        [string[]]$References
    )
    $outExe = Join-Path $OutDir $Name
    $args = @(
        "/nologo",
        "/optimize+",
        "/platform:x64",
        "/codepage:65001",
        "/utf8output",
        "/target:$Target",
        "/out:$outExe"
    )
    foreach ($r in $References) {
        $args += "/reference:$r"
    }
    foreach ($s in $Sources) {
        $args += (Join-Path $SrcDir $s)
    }

    Write-Host "Building $Name ..."
    $output = & $Csc @args 2>&1
    if ($LASTEXITCODE -ne 0) {
        $output | ForEach-Object { Write-Error $_ }
        throw "编译 $Name 失败 (exit=$LASTEXITCODE)。"
    }
    Write-Host "  -> $outExe"
}

$commonRefs = @(
    "System.dll",
    "System.Core.dll",
    "System.Management.dll",
    "System.Web.Extensions.dll"
)

Invoke-Csc -Name "TunnelGuard.exe" -Target "winexe" `
    -Sources @("Common.cs", "TunnelGuard.cs") `
    -References $commonRefs

Invoke-Csc -Name "RouteMonitor.exe" -Target "winexe" `
    -Sources @("Common.cs", "RouteShelfWindow.cs", "RouteMonitor.cs") `
    -References ($commonRefs + @(
        "System.Drawing.dll",
        "System.Net.Http.dll",
        "System.Windows.Forms.dll",
        "System.Xaml.dll",
        (Join-Path $WpfDir "PresentationCore.dll"),
        (Join-Path $WpfDir "PresentationFramework.dll"),
        (Join-Path $WpfDir "WindowsBase.dll")
    ))

Invoke-Csc -Name "AntigravityLauncher.exe" -Target "winexe" `
    -Sources @("Common.cs", "AntigravityLauncher.cs") `
    -References ($commonRefs + @("System.Windows.Forms.dll"))

Write-Host "Windows 构建完成：$OutDir"
