param(
    [string]$Version = "1.0.0",
    [switch]$FrameworkDependent
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
$DistDir = Join-Path $RepoRoot "dist"
$PortableStage = Join-Path $DistDir "portable"
$AppProj = Join-Path $RepoRoot "src\AnyHub\AnyHub.csproj"
$InstallerProj = Join-Path $RepoRoot "installer\AnyHub.Installer.csproj"
$PayloadZip = Join-Path $RepoRoot "installer\payload.zip"

$SelfContained = if ($FrameworkDependent) { "false" } else { "true" }
Write-Host "=== Building AnyHub v$Version (SelfContained=$SelfContained) ===" -ForegroundColor Cyan

if (Test-Path $DistDir) { Remove-Item -Recurse -Force $DistDir }
New-Item -ItemType Directory -Path $PortableStage -Force | Out-Null

# 1. Publish Portable App (win-x64)
Write-Host "[1/4] Publishing AnyHub win-x64..." -ForegroundColor Yellow
dotnet publish $AppProj `
    -c Release `
    -r win-x64 `
    --self-contained $SelfContained `
    -p:PublishReadyToRun=false `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -p:Version=$Version `
    -o $PortableStage

if ($LASTEXITCODE -ne 0) { throw "dotnet publish AnyHub failed!" }

# Add a clean README.txt inside the portable folder
@"
AnyHub v$Version (Portable Edition)
===================================
1. Run AnyHub.exe directly (no installation required).
2. Connect your AI Agent (Antigravity, Claude Code, Codex CLI, WorkBuddy, DeepSeek) from the first screen.
3. Your custom JSON drivers are stored in: %LOCALAPPDATA%\AnyHub\drivers\
   (Hot-reloaded automatically without restarting or recompiling!)
"@ | Set-Content -Encoding UTF8 (Join-Path $PortableStage "README.txt")

# 2. Pack Portable ZIP
$PortableZip = Join-Path $DistDir "AnyHub-v$Version-win-x64-portable.zip"
Write-Host "[2/4] Packing Portable ZIP -> $PortableZip" -ForegroundColor Yellow
Compress-Archive -Path (Join-Path $PortableStage "*") -DestinationPath $PortableZip -CompressionLevel Optimal -Force

# 3. Copy payload.zip into installer/ and build Single-File Setup EXE
Write-Host "[3/4] Building Native Windows Setup EXE..." -ForegroundColor Yellow
Copy-Item $PortableZip $PayloadZip -Force
$InstallerOut = Join-Path $DistDir "installer-stage"

dotnet publish $InstallerProj `
    -c Release `
    -r win-x64 `
    --self-contained $SelfContained `
    -p:PublishSingleFile=true `
    -p:EnableCompressionInSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -p:Version=$Version `
    -o $InstallerOut

if ($LASTEXITCODE -ne 0) { throw "dotnet publish Installer failed!" }

$SetupExe = Join-Path $DistDir "AnyHub-v$Version-win-x64-Setup.exe"
Copy-Item (Join-Path $InstallerOut "AnyHub-Setup.exe") $SetupExe -Force

# Cleanup temporary staging files
Remove-Item $PayloadZip -Force -ErrorAction SilentlyContinue
Remove-Item $InstallerOut -Recurse -Force -ErrorAction SilentlyContinue

# 4. Generate SHA256 Checksums
Write-Host "[4/4] Generating SHA256SUMS.txt..." -ForegroundColor Yellow
$Hashes = @(
    (Get-FileHash $PortableZip -Algorithm SHA256),
    (Get-FileHash $SetupExe -Algorithm SHA256)
) | ForEach-Object { "$($_.Hash.ToLower())  $(Split-Path -Leaf $_.Path)" }
$Hashes | Set-Content -Encoding UTF8 (Join-Path $DistDir "SHA256SUMS.txt")

Write-Host ""
Write-Host "Build succeeded!" -ForegroundColor Green
Get-ChildItem $DistDir -File | Format-Table Name, @{Label="Size (MB)"; Expression={[math]::Round($_.Length / 1MB, 2)}} -AutoSize
