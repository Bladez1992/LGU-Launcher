<#
.SYNOPSIS
  Installs everything needed to build LGULauncher and optionally builds it.
.USAGE
  Right-click > Run with PowerShell, or from a PowerShell prompt:
    powershell -ExecutionPolicy Bypass -File .\Setup-BuildEnv.ps1
  Add -Build to also publish LGULauncher.exe (run it from the LGULauncher project folder).
#>
param([switch]$Build)

$ErrorActionPreference = 'Stop'

function Refresh-Path {
    $env:Path = [Environment]::GetEnvironmentVariable('Path','Machine') + ';' +
                [Environment]::GetEnvironmentVariable('Path','User')
}

function Has-Command($name) { [bool](Get-Command $name -ErrorAction SilentlyContinue) }

function Has-DotNet8Sdk {
    if (-not (Has-Command dotnet)) { return $false }
    return [bool]((& dotnet --list-sdks 2>$null) | Where-Object { $_ -match '^8\.' })
}

function Has-WebView2 {
    $keys = @(
        'HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}',
        'HKLM:\SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}',
        'HKCU:\Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'
    )
    foreach ($k in $keys) {
        $v = (Get-ItemProperty $k -ErrorAction SilentlyContinue).pv
        if ($v -and $v -ne '0.0.0.0') { return $true }
    }
    return $false
}

$haveWinget = Has-Command winget

# ---- .NET 8 SDK ----
if (Has-DotNet8Sdk) {
    Write-Host '[ok] .NET 8 SDK already installed' -ForegroundColor Green
} else {
    Write-Host 'Installing .NET 8 SDK...' -ForegroundColor Cyan
    if ($haveWinget) {
        winget install --id Microsoft.DotNet.SDK.8 -e --accept-package-agreements --accept-source-agreements
    } else {
        $script = Join-Path $env:TEMP 'dotnet-install.ps1'
        Invoke-WebRequest 'https://dot.net/v1/dotnet-install.ps1' -OutFile $script
        & $script -Channel 8.0
        $env:Path = "$env:LOCALAPPDATA\Microsoft\dotnet;$env:Path"
        [Environment]::SetEnvironmentVariable('Path',
            "$env:LOCALAPPDATA\Microsoft\dotnet;" + [Environment]::GetEnvironmentVariable('Path','User'), 'User')
    }
    Refresh-Path
    if (-not (Has-DotNet8Sdk)) { Write-Warning 'dotnet not detected yet - open a NEW PowerShell window and re-run if the build fails.' }
}

# ---- WebView2 Runtime (needed to RUN the app; build doesn't need it) ----
if (Has-WebView2) {
    Write-Host '[ok] WebView2 Runtime already installed' -ForegroundColor Green
} else {
    Write-Host 'Installing WebView2 Runtime...' -ForegroundColor Cyan
    if ($haveWinget) {
        winget install --id Microsoft.EdgeWebView2Runtime -e --accept-package-agreements --accept-source-agreements
    } else {
        $setup = Join-Path $env:TEMP 'MicrosoftEdgeWebview2Setup.exe'
        Invoke-WebRequest 'https://go.microsoft.com/fwlink/p/?LinkId=2124703' -OutFile $setup
        Start-Process $setup -ArgumentList '/silent','/install' -Wait
    }
}

# ---- NuGet source sanity check (WebView2 package is restored from nuget.org) ----
try {
    $src = (& dotnet nuget list source 2>$null) -join "`n"
    if ($src -notmatch 'nuget\.org') {
        Write-Host 'Adding nuget.org package source...' -ForegroundColor Cyan
        & dotnet nuget add source 'https://api.nuget.org/v3/index.json' --name nuget.org
    }
} catch { }

Write-Host "`nAll dependencies are in place." -ForegroundColor Green

# ---- Optional build ----
if ($Build) {
    if (-not (Test-Path '.\LGULauncher.csproj')) {
        Write-Error 'LGULauncher.csproj not found. Run this script from inside the LGULauncher folder.'
    }
    dotnet publish -c Release -r win-x64 --self-contained true `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
    $out = Join-Path (Get-Location) 'bin\Release\net8.0-windows\win-x64\publish'
    Write-Host "`nBuilt: $out\LGULauncher.exe" -ForegroundColor Green
    Start-Process explorer.exe $out
}
