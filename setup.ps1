# ==============================================================================
# Candied Workbench - Automated Environment Setup & MCP Publisher
# ==============================================================================
[CmdletBinding()]
param(
    [switch]$SkipTests = $false
)

$ErrorActionPreference = "Stop"

Write-Host "==================================================================" -ForegroundColor Cyan
Write-Host "       Candied Workbench - Setup & MCP Verification               " -ForegroundColor Cyan
Write-Host "==================================================================" -ForegroundColor Cyan

# 1. Check prerequisites
Write-Host "`n[1/5] Checking .NET SDK..." -ForegroundColor Yellow
$dotnetVersion = dotnet --version
if ($LASTEXITCODE -ne 0) {
    Write-Error ".NET SDK is not installed or not in PATH. Please install .NET 9 SDK."
    exit 1
}
Write-Host "Found .NET SDK version: $dotnetVersion" -ForegroundColor Green

# 2. Run verification script if not skipped
if (-not $SkipTests) {
    Write-Host "`n[2/5] Running test suite and architecture boundary verification..." -ForegroundColor Yellow
    powershell -ExecutionPolicy Bypass -File .\check.ps1
    if ($LASTEXITCODE -ne 0) {
        Write-Error "Verification script failed. Please fix any errors before deploying."
        exit $LASTEXITCODE
    }
} else {
    Write-Host "`n[2/5] Skipping tests (-SkipTests specified)..." -ForegroundColor DarkGray
}

# 3. Publish Candied.Agent and Candied.Studio standalone binaries
Write-Host "`n[3/5] Publishing Candied.Agent and Candied.Studio to ./publish..." -ForegroundColor Yellow
Get-Process -Name "Candied.Agent", "Candied.Studio" -ErrorAction SilentlyContinue | ForEach-Object {
    Write-Host "Stopping existing $($_.ProcessName) process (PID: $($_.Id))..." -ForegroundColor DarkYellow
    Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue
}

dotnet publish src/Candied.Agent -c Release -o publish
if ($LASTEXITCODE -ne 0) {
    Write-Error "Failed to publish Candied.Agent."
    exit $LASTEXITCODE
}

dotnet publish src/Candied.Studio -c Release -o publish
if ($LASTEXITCODE -ne 0) {
    Write-Error "Failed to publish Candied.Studio."
    exit $LASTEXITCODE
}

foreach ($tfm in @("net35", "net472")) {
    $srcSensorDir = Join-Path "src\VisionSensors\Candied.VisionSensors.UnityMono\bin\Release" $tfm
    $dstSensorDir = Join-Path "publish\VisionSensors" $tfm
    if (Test-Path $srcSensorDir) {
        New-Item -ItemType Directory -Path $dstSensorDir -Force | Out-Null
        Copy-Item (Join-Path $srcSensorDir "Candied.VisionSensors.UnityMono.dll") $dstSensorDir -Force -ErrorAction SilentlyContinue
        Copy-Item (Join-Path $srcSensorDir "Candied.Vision.Protocol.dll") $dstSensorDir -Force -ErrorAction SilentlyContinue
    }
}

$publishedExe = (Get-Item .\publish\Candied.Agent.exe).FullName
Write-Host "Published successfully: $publishedExe" -ForegroundColor Green

# 4. Verify published binary responds to MCP ping
Write-Host "`n[4/5] Verifying MCP Server communication..." -ForegroundColor Yellow
$pingPayload = '{"jsonrpc":"2.0","id":1,"method":"ping"}'
$response = $pingPayload | .\publish\Candied.Agent.exe
if ($response -match '"result":\{\}') {
    Write-Host "MCP Server ping verification PASSED!" -ForegroundColor Green
} else {
    Write-Warning "MCP Server ping verification returned unexpected output: $response"
}

# 5. Sync Antigravity plugin if installed at ~/.gemini/config/plugins/candied
Write-Host "`n[5/5] Checking Antigravity plugin installation..." -ForegroundColor Yellow
$antigravityPluginDir = Join-Path $env:USERPROFILE ".gemini\config\plugins\candied"
if (Test-Path $antigravityPluginDir) {
    $utf8NoBom = [System.Text.UTF8Encoding]::new($false)
    $rulesDir = Join-Path $antigravityPluginDir "rules"
    $skillDir = Join-Path $antigravityPluginDir "skills\candied-modding"
    New-Item -ItemType Directory -Path $rulesDir -Force | Out-Null
    New-Item -ItemType Directory -Path $skillDir -Force | Out-Null

    $pluginJson = @{
        name = "candied"
        displayName = "Candied"
        version = "2.0.0"
        description = "Multi-platform game reverse-engineering, 2-Tier Live Vision (Candied Studio), and modding workbench: inspect PC games or ROMs, extract code into SQLite FTS5, inspect assets, scaffold/build mods, host targets live, and read runtime logs."
        suggestedPrompts = @(
            "Inspect the game at J:\Games\MyGame and brainstorm or scaffold a mod"
            "Launch my target in Candied Studio, capture a screenshot, and verify UI controls"
            "Search extracted symbols and code for player movement, then build a mod"
        )
    } | ConvertTo-Json -Depth 4
    [System.IO.File]::WriteAllText((Join-Path $antigravityPluginDir "plugin.json"), $pluginJson + "`n", $utf8NoBom)

    $mcpJson = @{
        mcpServers = @{
            workbench = @{
                command = $publishedExe
                args = @()
            }
        }
    } | ConvertTo-Json -Depth 4
    [System.IO.File]::WriteAllText((Join-Path $antigravityPluginDir "mcp_config.json"), $mcpJson + "`n", $utf8NoBom)

    $rulesContent = @'
# Candied Global Rules

- Whenever the user asks to inspect, reverse-engineer, mod, or live-test a PC game or emulated ROM, always use the `candied_workbench` MCP server tools and read the `candied-modding` skill.
- Before generating or synthesizing new game assets (`prepare-asset-brief`, `generate-3d-asset`, `ingest-asset-candidate`), always ask the user their preferred asset style (`Vanilla`, `Custom`, or `Free`) and always require real human visual review (`review-asset-job` via Studio or explicit chat confirmation) — never self-approve assets.
- When `request-human-action` or `review-asset-job` returns `status: "Waiting"`, immediately re-call it with the returned `requestId`/`reviewId` (never tell the user Studio closed or timed out).
- NEVER launch `Candied.Studio.exe`, `Candied.Agent.exe game-launch`, or target games through a shell/terminal (`run_command`) — sandboxed shells run on hidden `exebox-*` desktops invisible to the user and Candied blocks non-interactive Studio launches.
- If `candied_workbench` is unavailable or disconnected (for example right after running `setup.ps1`), STOP immediately and ask the user to reload/reconnect the MCP server — never fall back to CLI/PowerShell.
- Always call `game-close` before `build`, and ask for explicit confirmation before modifying online/multiplayer or anti-cheat-protected titles.
'@
    [System.IO.File]::WriteAllText((Join-Path $rulesDir "AGENTS.md"), ($rulesContent -replace "`r`n", "`n") + "`n", $utf8NoBom)

    $moddingBody = [System.IO.File]::ReadAllText((Join-Path $PSScriptRoot "MODDING.md"), [System.Text.Encoding]::UTF8)
    $skillHeader = @'
---
name: candied-modding
description: Universal multi-platform game reverse-engineering, 2-Tier Live Vision (Candied Studio), and modding workflow using the candied_workbench MCP server.
---

'@
    $skillContent = (($skillHeader -replace "`r`n", "`n") + ($moddingBody -replace "`r`n", "`n").TrimEnd()) + "`n"
    [System.IO.File]::WriteAllText((Join-Path $skillDir "SKILL.md"), $skillContent, $utf8NoBom)

    $pluginReadme = @'
# Candied MCP Plugin for Antigravity (v2.0.0)

Exposes the **Candied** multi-platform modding & 2-Tier Live Vision workbench (`candied_workbench`) to Antigravity (33 MCP tools across reverse-engineering, SQLite FTS5 search, offline/runtime assets, mod scaffolding/building, Candied Studio live hosting, 3-channel input, temporal contact-sheets, and `request-human-action` Co-Pilot playtesting).

## Bundle Contents
- `mcp_config.json` — Registers the `workbench` MCP server (`candied_workbench` in Antigravity) pointing to `./publish/Candied.Agent.exe`.
- `rules/AGENTS.md` — Lightweight always-on guardrail keeping agents on `candied_workbench` and forbidding hidden `exebox-*` shell Studio launches.
- `skills/candied-modding/SKILL.md` — Full `MODDING.md` operational playbook synced automatically by `.\setup.ps1`.

## Updating After Code Changes
Run from the Candied repository root:
```powershell
.\setup.ps1
```
Then reload/reconnect the Candied plugin/MCP server (`candied_workbench`) in Antigravity so it restarts `Candied.Agent.exe` and refreshes `tools/list`.
'@
    [System.IO.File]::WriteAllText((Join-Path $antigravityPluginDir "README.md"), ($pluginReadme -replace "`r`n", "`n") + "`n", $utf8NoBom)

    Write-Host "Synced Antigravity plugin v2.0 ('candied_workbench') at: $antigravityPluginDir" -ForegroundColor Green
} else {
    Write-Host "No Antigravity plugin directory found at $antigravityPluginDir (skipping plugin sync)." -ForegroundColor DarkGray
}

Write-Host "`n==================================================================" -ForegroundColor Cyan
Write-Host "  Setup Complete! Candied MCP Server is ready for AI agents." -ForegroundColor Green
Write-Host "==================================================================" -ForegroundColor Cyan
Write-Host "IMPORTANT: Because setup.ps1 stopped running Candied.Agent processes, reload/reconnect the Candied MCP server in your IDE (e.g. 'candied_workbench' in Antigravity) before calling 'game-launch'." -ForegroundColor Yellow
Write-Host "To configure standalone in Claude Code, Codex, Cursor, or Antigravity, point your mcp_config.json to:" -ForegroundColor White
Write-Host @"
{
  "mcpServers": {
    "Candied": {
      "command": "$($publishedExe -replace '\\', '\\')",
      "args": []
    }
  }
}
"@ -ForegroundColor Gray
