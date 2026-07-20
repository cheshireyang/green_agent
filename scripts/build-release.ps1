#Requires -Version 5.1
$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $PSScriptRoot
$AgentProj = Join-Path $Root "src\PortableAgent\PortableAgent.csproj"
$EchoProj = Join-Path $Root "src\McpEchoServer\McpEchoServer.csproj"
$Release = Join-Path $Root "release"
$Assets = Join-Path $Root "assets"
$OutAgent = Join-Path $Root "src\PortableAgent\bin\Release\net8.0\win-x64\publish"
$OutEcho = Join-Path $Root "src\McpEchoServer\bin\Release\net8.0\win-x64\publish"

Write-Host "Building PortableAgent (self-contained win-x64)..."
dotnet publish $AgentProj -c Release -r win-x64 --self-contained true /p:PublishSingleFile=true /p:DebugType=None /p:DebugSymbols=false
if ($LASTEXITCODE -ne 0) { throw "PortableAgent publish failed" }

Write-Host "Building McpEchoServer..."
dotnet publish $EchoProj -c Release -r win-x64 --self-contained true /p:PublishSingleFile=true /p:DebugType=None /p:DebugSymbols=false
if ($LASTEXITCODE -ne 0) { throw "McpEchoServer publish failed" }

if (Test-Path $Release) {
    Remove-Item -LiteralPath $Release -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $Release | Out-Null

Copy-Item (Join-Path $OutAgent "PortableAgent.exe") $Release -Force
Copy-Item (Join-Path $OutEcho "McpEchoServer.exe") $Release -Force

# assets
Copy-Item (Join-Path $Assets "config") (Join-Path $Release "config") -Recurse -Force
Copy-Item (Join-Path $Assets "skills") (Join-Path $Release "skills") -Recurse -Force
Copy-Item (Join-Path $Assets "workspace") (Join-Path $Release "workspace") -Recurse -Force
Copy-Item (Join-Path $Assets "logs") (Join-Path $Release "logs") -Recurse -Force
Copy-Item (Join-Path $Assets "mcp") (Join-Path $Release "mcp") -Recurse -Force
Copy-Item (Join-Path $Root "LICENSE.txt") $Release -Force
Copy-Item (Join-Path $Root "README.md") (Join-Path $Release "README.md") -Force

# runtime settings / mcp from examples if missing names
$settingsExample = Join-Path $Release "config\settings.json.example"
$settings = Join-Path $Release "config\settings.json"
if (-not (Test-Path $settings)) {
    Copy-Item $settingsExample $settings -Force
}

$mcpExample = Join-Path $Release "config\mcp.json.example"
$mcp = Join-Path $Release "config\mcp.json"
if (-not (Test-Path $mcp)) {
    # default: enable bundled echo server
    $mcpJson = @'
{
  "servers": {
    "echo": {
      "enabled": true,
      "transport": "stdio",
      "command": "${AGENT_ROOT}/McpEchoServer.exe",
      "args": [],
      "env": {},
      "source": {
        "type": "bundled",
        "package": "McpEchoServer"
      }
    }
  }
}
'@
    Set-Content -LiteralPath $mcp -Value $mcpJson -Encoding UTF8
    Copy-Item $mcpExample (Join-Path $Release "config\mcp.json.example") -Force -ErrorAction SilentlyContinue
}

# launchers (English names only in script source to avoid encoding issues on some hosts)
function Write-Bat([string] $Name, [string] $Body) {
    $path = Join-Path $Release $Name
    [System.IO.File]::WriteAllText($path, $Body, [System.Text.UTF8Encoding]::new($false))
}

$start = @"
@echo off
setlocal
cd /d "%~dp0"
PortableAgent.exe %*
set "ERR=%ERRORLEVEL%"
echo.
pause
exit /b %ERR%
"@
Write-Bat "start-agent.bat" $start

$cfg = @"
@echo off
setlocal
cd /d "%~dp0"
PortableAgent.exe configure %*
set "ERR=%ERRORLEVEL%"
echo.
pause
exit /b %ERR%
"@
Write-Bat "configure-api.bat" $cfg

$doc = @"
@echo off
setlocal
cd /d "%~dp0"
PortableAgent.exe doctor %*
set "ERR=%ERRORLEVEL%"
echo.
pause
exit /b %ERR%
"@
Write-Bat "health-check.bat" $doc

# Optional Chinese-named shortcuts (UTF-16 path via .NET)
$cnStart = [string]::new(@([char]0x542F, [char]0x52A8, [char]0x667A, [char]0x80FD, [char]0x4F53)) + ".bat"
$cnCfg = [string]::new(@([char]0x914D, [char]0x7F6E)) + "API.bat"
$cnDoc = [string]::new(@([char]0x4F53, [char]0x68C0)) + ".bat"
Write-Bat $cnStart $start
Write-Bat $cnCfg $cfg
Write-Bat $cnDoc $doc

$ver = "Portable Agent PRO 1.0.0`nBuilt: $(Get-Date -Format o)`n"
Set-Content -LiteralPath (Join-Path $Release "VERSION.txt") -Value $ver -Encoding ASCII

# ensure no source leaked
$leaks = Get-ChildItem $Release -Recurse -Include *.cs,*.csproj,*.pdb -ErrorAction SilentlyContinue
if ($leaks) {
    throw "Source/PDB leaked into release: $($leaks.FullName -join ', ')"
}

$hash = (Get-FileHash (Join-Path $Release "PortableAgent.exe") -Algorithm SHA256).Hash
Add-Content -LiteralPath (Join-Path $Release "VERSION.txt") -Value "PortableAgent.exe SHA256: $hash"

Write-Host ""
Write-Host "Release ready: $Release"
Write-Host "Copy ONLY the release folder to USB for closed distribution."
