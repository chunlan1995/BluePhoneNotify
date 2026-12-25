param(
    [string]$Version = '2.0.0',
    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot

if (-not $SkipBuild) {
    & (Join-Path $repoRoot 'build.ps1')
    if ($LASTEXITCODE -ne 0) { throw 'Core build.ps1 failed' }
}

$publishDir = Join-Path $repoRoot 'artifacts\publish'
$exeSource = Join-Path $publishDir 'PhoneNotify.exe'
if (-not (Test-Path $exeSource)) {
    throw "Published PhoneNotify.exe not found at $exeSource"
}

$releaseDir = Join-Path $repoRoot 'artifacts\release'
$stagingDir = Join-Path $repoRoot 'artifacts\installer-staging'
$payloadContentDir = Join-Path $stagingDir 'payload'

if (Test-Path $stagingDir) { Remove-Item -LiteralPath $stagingDir -Recurse -Force }
if (-not (Test-Path $releaseDir)) { New-Item -ItemType Directory -Path $releaseDir | Out-Null }
New-Item -ItemType Directory -Path $payloadContentDir | Out-Null

# 1. Stage clean release payload (ZERO user Data, ZERO personal messages)
Copy-Item -LiteralPath $exeSource -Destination (Join-Path $payloadContentDir 'PhoneNotify.exe') -Force
foreach ($doc in @('使用说明.txt', 'SCRCPY-LICENSE.txt', 'SCRCPY-SOURCE.txt')) {
    $docPath = Join-Path $repoRoot $doc
    if (Test-Path $docPath) {
        Copy-Item -LiteralPath $docPath -Destination (Join-Path $payloadContentDir $doc) -Force
    }
}

# 2. Build Portable ZIP & installer embedded payload.zip
$cleanVer = $Version.TrimStart('v', 'V')
$portableZip = Join-Path $releaseDir "BluePhoneNotify-Portable-v$cleanVer-win-x64.zip"
$payloadZip = Join-Path $stagingDir 'payload.zip'

if (Test-Path $portableZip) { Remove-Item -LiteralPath $portableZip -Force }
Compress-Archive -Path (Join-Path $payloadContentDir '*') -DestinationPath $portableZip -CompressionLevel Optimal
Copy-Item -LiteralPath $portableZip -Destination $payloadZip -Force

# 3. Publish self-contained graphical Setup Installer EXE
$installerProj = Join-Path $repoRoot 'installer\BluePhoneNotify.Installer\BluePhoneNotify.Installer.csproj'
$installerBuildOut = Join-Path $stagingDir 'setup-out'

dotnet publish $installerProj `
    -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:EnableCompressionInSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=None `
    -p:ReleaseVersion=$cleanVer `
    -p:PayloadZipPath=$payloadZip `
    -o $installerBuildOut
if ($LASTEXITCODE -ne 0) { throw 'Installer publish failed' }

$setupExe = Join-Path $releaseDir "BluePhoneNotify-Setup-v$cleanVer-win-x64.exe"
Copy-Item -LiteralPath (Join-Path $installerBuildOut 'BluePhoneNotify.Installer.exe') -Destination $setupExe -Force

# 4. Smoke-verify silent installation into isolated temp directory
$verifyDir = Join-Path $stagingDir 'verify-install'
$setupProc = Start-Process -FilePath $setupExe -ArgumentList @('--silent', "--dir=$verifyDir", '--no-shortcuts', '--no-launch') -Wait -PassThru
if ($setupProc.ExitCode -ne 0) {
    throw "Setup installer silent verification failed (ExitCode=$($setupProc.ExitCode))"
}
if (-not (Test-Path (Join-Path $verifyDir 'PhoneNotify.exe')) -or -not (Test-Path (Join-Path $verifyDir 'Uninstall-BluePhoneNotify.ps1'))) {
    throw 'Setup verification directory missing extracted files'
}

# 5. Generate SHA256SUMS.txt
$sumsPath = Join-Path $releaseDir 'SHA256SUMS.txt'
$sumLines = @($setupExe, $portableZip) | ForEach-Object {
    $h = (Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash.ToLowerInvariant()
    "$h  $(Split-Path -Leaf $_)"
}
Set-Content -LiteralPath $sumsPath -Value $sumLines -Encoding UTF8

Remove-Item -LiteralPath $stagingDir -Recurse -Force -ErrorAction SilentlyContinue

Write-Host "Release 安装包构建与安装自测通过："
Write-Host "  1) 图形安装程序: $setupExe"
Write-Host "  2) 绿色便携版:   $portableZip"
Write-Host "  3) 校验清单:     $sumsPath"
