#Requires -Version 5.1
$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $PSScriptRoot
$Exe = Join-Path $Root "release\PortableAgent.exe"
if (-not (Test-Path $Exe)) {
    throw "Build release first: scripts\build-release.ps1"
}

& $Exe doctor --root (Join-Path $Root "release")
if ($LASTEXITCODE -ne 0) { throw "doctor failed" }

& $Exe --version
Write-Host "smoke ok"
