param(
    [string]$OutputDir = "dist",
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"

if (Test-Path $OutputDir) {
    Remove-Item -Recurse -Force $OutputDir
}
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

$stageRoot = Join-Path $OutputDir "_stage"
New-Item -ItemType Directory -Force -Path $stageRoot | Out-Null

Write-Host "==> Publishing EdgeKit.App (Framework-Dependent)..." -ForegroundColor Cyan
$appFdStage = Join-Path $stageRoot "app-fd"
dotnet publish "src\EdgeKit.App\EdgeKit.App.csproj" -c $Configuration -r win-x64 --self-contained false -o $appFdStage
Compress-Archive -Path "$appFdStage\*" -DestinationPath (Join-Path $OutputDir "EdgeKit-App-win-x64.zip") -Force

Write-Host "==> Publishing EdgeKit.App (Standalone / Self-Contained)..." -ForegroundColor Cyan
$appScStage = Join-Path $stageRoot "app-sc"
dotnet publish "src\EdgeKit.App\EdgeKit.App.csproj" -c $Configuration -r win-x64 --self-contained true -o $appScStage
Compress-Archive -Path "$appScStage\*" -DestinationPath (Join-Path $OutputDir "EdgeKit-App-win-x64-standalone.zip") -Force

Write-Host "==> Publishing EdgeKit.Installer (Framework-Dependent)..." -ForegroundColor Cyan
$instFdStage = Join-Path $stageRoot "installer-fd"
dotnet publish "src\EdgeKit.Installer\EdgeKit.Installer.csproj" -c $Configuration -r win-x64 --self-contained false -p:PublishSingleFile=true -o $instFdStage
Copy-Item (Join-Path $instFdStage "EdgeKit.Installer.exe") (Join-Path $OutputDir "EdgeKit-Setup-win-x64.exe") -Force

Write-Host "==> Publishing EdgeKit.Installer (Standalone / Self-Contained)..." -ForegroundColor Cyan
$instScStage = Join-Path $stageRoot "installer-sc"
dotnet publish "src\EdgeKit.Installer\EdgeKit.Installer.csproj" -c $Configuration -r win-x64 --self-contained true -p:PublishSingleFile=true -p:InstallerFlavor=Standalone -o $instScStage
Copy-Item (Join-Path $instScStage "EdgeKit.Installer.exe") (Join-Path $OutputDir "EdgeKit-Setup-win-x64-standalone.exe") -Force

Write-Host "==> Building & packaging all modules in src\Modules\*..." -ForegroundColor Cyan
$moduleProjects = Get-ChildItem -Path "src\Modules" -Recurse -Filter "*.csproj"
foreach ($proj in $moduleProjects) {
    $asmName = [System.IO.Path]::GetFileNameWithoutExtension($proj.Name)
    $modStage = Join-Path $stageRoot $asmName
    Write-Host "    -> $asmName" -ForegroundColor Yellow
    dotnet build $proj.FullName -c $Configuration -o $modStage
    # Remove debug symbols and host-provided shared assemblies to keep module packages ultra-lightweight
    Get-ChildItem -Path $modStage -Include "*.pdb","EdgeKit.Core.*","Microsoft.Data.Sqlite.*","SQLitePCLRaw.*" -File -ErrorAction SilentlyContinue | Remove-Item -Force
    $runtimesDir = Join-Path $modStage "runtimes"
    if (Test-Path $runtimesDir) { Remove-Item -Recurse -Force $runtimesDir }
    Compress-Archive -Path "$modStage\*" -DestinationPath (Join-Path $OutputDir "$asmName.zip") -Force
}

# Generate SHA256 checksums for all release artifacts
$checksumLines = @()
Get-ChildItem -Path $OutputDir -File | Sort-Object Name | ForEach-Object {
    $hash = (Get-FileHash -Path $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $checksumLines += "$hash  $($_.Name)"
}
$checksumLines | Set-Content -Path (Join-Path $OutputDir "SHA256SUMS.txt") -Encoding UTF8

Remove-Item -Recurse -Force $stageRoot
Write-Host "`n==> Release packaging complete! Artifacts in '$OutputDir':" -ForegroundColor Green
Get-ChildItem -Path $OutputDir -File | Format-Table Name, @{Label="Size (KB)"; Expression={[math]::Round($_.Length / 1KB, 1)}} -AutoSize
