[CmdletBinding()]
param(
    [switch]$SkipInstallerCompile
)

$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$dotnet = Join-Path $repoRoot '.dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) {
    $dotnet = 'dotnet'
}

$env:DOTNET_CLI_HOME = Join-Path $repoRoot '.dotnet-home'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'

$csproj = Join-Path $repoRoot 'windows\AShare.Windows.csproj'
$serviceCsproj = Join-Path $repoRoot 'windows\service\AShare.Service.csproj'
$distDir = Join-Path $repoRoot 'dist'
$publishDir = Join-Path $distDir 'publish'

Write-Host 'Restoring AShare.Service for Windows x64...'
& $dotnet restore $serviceCsproj --runtime win-x64
if ($LASTEXITCODE -ne 0) {
    throw "AShare.Service restore failed with exit code $LASTEXITCODE"
}

if (Test-Path $publishDir) {
    Remove-Item -LiteralPath $publishDir -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $publishDir | Out-Null

Write-Host 'Publishing AShare.Windows (self-contained for Windows x64)...'
& $dotnet publish $csproj `
    --configuration Release `
    --runtime win-x64 `
    --self-contained true `
    --output $publishDir
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

$servicePublishDir = Join-Path $publishDir 'service'
Write-Host 'Publishing AShare.Service (self-contained for Windows x64)...'
& $dotnet publish $serviceCsproj `
    --configuration Release `
    --runtime win-x64 `
    --self-contained true `
    --output $servicePublishDir
if ($LASTEXITCODE -ne 0) {
    throw "AShare.Service publish failed with exit code $LASTEXITCODE"
}

$requiredPaths = @(
    (Join-Path $publishDir 'AShare.Windows.exe'),
    (Join-Path $publishDir 'service\AShare.Service.exe'),
    (Join-Path $publishDir 'tools\platform-tools\adb.exe'),
    (Join-Path $publishDir 'InstallVirtualDisplayDriver.ps1')
)

foreach ($path in $requiredPaths) {
    if (-not (Test-Path $path)) {
        throw "Missing required publish artifact: $path"
    }
}

$portableZip = Join-Path $distDir 'AShare-Windows-1.0.0-win-x64-portable.zip'
if (Test-Path $portableZip) {
    Remove-Item -LiteralPath $portableZip -Force
}
Compress-Archive -Path (Join-Path $publishDir '*') -DestinationPath $portableZip -CompressionLevel Optimal
Write-Host "Created portable package: $portableZip"

if (-not $SkipInstallerCompile) {
    $isccCandidates = @(
        (Get-Command iscc.exe -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source -ErrorAction SilentlyContinue),
        'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
        'C:\Program Files\Inno Setup 6\ISCC.exe',
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
    ) | Where-Object { $_ -and (Test-Path $_) }

    $iscc = $isccCandidates | Select-Object -First 1
    if ($iscc) {
        $issFile = Join-Path $PSScriptRoot 'AShareSetup.iss'
        Write-Host "Compiling Inno Setup installer with $iscc..."
        & $iscc $issFile
        if ($LASTEXITCODE -ne 0) {
            throw "ISCC failed with exit code $LASTEXITCODE"
        }
    }
    else {
        Write-Warning 'Inno Setup 6 (ISCC.exe) was not found; skipped .exe installer compilation. Portable ZIP and publish/ were generated.'
    }
}

$checksumFile = Join-Path $distDir 'SHA256SUMS.txt'
$filesToHash = Get-ChildItem -LiteralPath $distDir -File |
    Where-Object { $_.Name -ne 'SHA256SUMS.txt' } |
    Sort-Object Name

$lines = [System.Collections.Generic.List[string]]::new()
foreach ($file in $filesToHash) {
    $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $lines.Add("$hash  $($file.Name)")
}
foreach ($rel in @('AShare.Windows.exe', 'service\AShare.Service.exe', 'tools\platform-tools\adb.exe', 'InstallVirtualDisplayDriver.ps1')) {
    $full = Join-Path $publishDir $rel
    $hash = (Get-FileHash -LiteralPath $full -Algorithm SHA256).Hash.ToLowerInvariant()
    $lines.Add("$hash  publish\$rel")
}

Set-Content -LiteralPath $checksumFile -Value $lines -Encoding utf8
Write-Host "Wrote checksums: $checksumFile"
