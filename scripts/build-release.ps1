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

# 2. Build Portable ZIP (no Data/ so unzipping over existing portable folder never overwrites Data/)
#    and installer embedded payload.zip (includes sanitized seed Data/mapping-default.json which InstallEngine ONLY writes when missing!)
$cleanVer = $Version.TrimStart('v', 'V')
$portableZip = Join-Path $releaseDir "BluePhoneNotify-Portable-v$cleanVer-win-x64.zip"
$payloadZip = Join-Path $stagingDir 'payload.zip'

if (Test-Path $portableZip) { Remove-Item -LiteralPath $portableZip -Force }
Compress-Archive -Path (Join-Path $payloadContentDir '*') -DestinationPath $portableZip -CompressionLevel Optimal

$seedDataDir = Join-Path $payloadContentDir 'Data'
New-Item -ItemType Directory -Path $seedDataDir -Force | Out-Null
$seedMappingJson = @'
{
  "DisplayName": "Default \u9ED8\u8BA4",
  "Fps": true,
  "CameraMode": 1,
  "CameraHoldKey": 2,
  "FreeCursorKey": 18,
  "AltCursorMode": 0,
  "WheelEnabled": true,
  "WheelX": 0.19796954,
  "WheelY": 0.7457627,
  "Radius": 0.085,
  "WheelSprintKey": 160,
  "WheelSprintMultiplier": 1.65,
  "AimX": 0.7116048,
  "AimY": 0.3637138,
  "Sensitivity": 1,
  "VerticalSensitivity": 1,
  "LookRange": 0.18,
  "InvertY": false,
  "FireRecoilVerticalSpeed": 0,
  "Bindings": [
    { "Name": "\u5C04\u51FB", "Key": 1, "X": 0.87226856, "Y": 0.6920554, "Kind": 0, "EndX": 0.9, "EndY": 0.55, "SwipeDurationMs": 110, "TurboCps": 12, "FreeLookSensitivity": 1 },
    { "Name": "\u7784\u51C6", "Key": 2, "X": 0.94162434, "Y": 0.64830506, "Kind": 0, "EndX": 0.9, "EndY": 0.35, "SwipeDurationMs": 110, "TurboCps": 12, "FreeLookSensitivity": 1 },
    { "Name": "\u6362\u5F39", "Key": 82, "X": 0.8805507, "Y": 0.8744236, "Kind": 0, "EndX": 0.86, "EndY": 0.62, "SwipeDurationMs": 110, "TurboCps": 12, "FreeLookSensitivity": 1 },
    { "Name": "\u8DF3\u8DC3", "Key": 32, "X": 0.95857793, "Y": 0.78520024, "Kind": 0, "EndX": 0.98, "EndY": 0.68, "SwipeDurationMs": 110, "TurboCps": 12, "FreeLookSensitivity": 1 },
    { "Name": "\u8E72\u4F0F", "Key": 67, "X": 0.9467005, "Y": 0.9004237, "Kind": 0, "EndX": 0.92, "EndY": 0.78, "SwipeDurationMs": 110, "TurboCps": 12, "FreeLookSensitivity": 1 },
    { "Name": "\u6309\u952E 6", "Key": 49, "X": 0.45177665, "Y": 0.9088983, "Kind": 0, "EndX": 0.62, "EndY": 0.38, "SwipeDurationMs": 110, "TurboCps": 12, "FreeLookSensitivity": 1 },
    { "Name": "\u6309\u952E 7", "Key": 50, "X": 0.56262696, "Y": 0.90677965, "Kind": 0, "EndX": 0.68, "EndY": 0.38, "SwipeDurationMs": 110, "TurboCps": 12, "FreeLookSensitivity": 1 },
    { "Name": "\u6309\u952E 8", "Key": 81, "X": 0.25888324, "Y": 0.43220338, "Kind": 0, "EndX": 0.74, "EndY": 0.38, "SwipeDurationMs": 110, "TurboCps": 12, "FreeLookSensitivity": 1 },
    { "Name": "\u6309\u952E 9", "Key": 69, "X": 0.31257206, "Y": 0.43597865, "Kind": 0, "EndX": 0.8, "EndY": 0.38, "SwipeDurationMs": 110, "TurboCps": 12, "FreeLookSensitivity": 1 },
    { "Name": "\u6309\u952E 10", "Key": 16, "X": 0.19712351, "Y": 0.44067797, "Kind": 0, "EndX": 0.54, "EndY": 0.26, "SwipeDurationMs": 110, "TurboCps": 12, "FreeLookSensitivity": 1 },
    { "Name": "\u6309\u952E 11", "Key": 88, "X": 0.7529611, "Y": 0.8919492, "Kind": 0, "EndX": 0.6, "EndY": 0.26, "SwipeDurationMs": 110, "TurboCps": 12, "FreeLookSensitivity": 1 },
    { "Name": "\u6309\u952E 12", "Key": 17, "X": 0.8087987, "Y": 0.90254235, "Kind": 0, "EndX": 0.66, "EndY": 0.26, "SwipeDurationMs": 110, "TurboCps": 12, "FreeLookSensitivity": 1 },
    { "Name": "\u6309\u952E 13", "Key": 84, "X": 0.1252115, "Y": 0.28177965, "Kind": 0, "EndX": 0.72, "EndY": 0.26, "SwipeDurationMs": 110, "TurboCps": 12, "FreeLookSensitivity": 1 },
    { "Name": "\u6309\u952E 14", "Key": 66, "X": 0.088435374, "Y": 0.50678736, "Kind": 0, "EndX": 0.54, "EndY": 0.34, "SwipeDurationMs": 110, "TurboCps": 12, "FreeLookSensitivity": 1 },
    { "Name": "\u6309\u952E 15", "Key": 70, "X": 0.72419626, "Y": 0.59322035, "Kind": 0, "EndX": 0.6, "EndY": 0.34, "SwipeDurationMs": 110, "TurboCps": 12, "FreeLookSensitivity": 1 },
    { "Name": "\u6309\u952E 16", "Key": 52, "X": 0.35109982, "Y": 0.904661, "Kind": 0, "EndX": 0.66, "EndY": 0.34, "SwipeDurationMs": 110, "TurboCps": 12, "FreeLookSensitivity": 1 },
    { "Name": "\u6309\u952E 17", "Key": 71, "X": 0.71319795, "Y": 0.8961864, "Kind": 0, "EndX": 0.72, "EndY": 0.34, "SwipeDurationMs": 110, "TurboCps": 12, "FreeLookSensitivity": 1 },
    { "Name": "\u6309\u952E 18", "Key": 51, "X": 0.6319797, "Y": 0.8961864, "Kind": 0, "EndX": 0.54, "EndY": 0.42, "SwipeDurationMs": 110, "TurboCps": 12, "FreeLookSensitivity": 1 },
    { "Name": "\u6309\u952E 19", "Key": 90, "X": 0.68443316, "Y": 0.42161018, "Kind": 0, "EndX": 0.6, "EndY": 0.42, "SwipeDurationMs": 110, "TurboCps": 12, "FreeLookSensitivity": 1 }
  ]
}
'@
Set-Content -LiteralPath (Join-Path $seedDataDir 'mapping-default.json') -Value $seedMappingJson -Encoding UTF8
Compress-Archive -Path (Join-Path $payloadContentDir '*') -DestinationPath $payloadZip -CompressionLevel Optimal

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

# 4. Smoke-verify both fresh silent installation AND in-place upgrade preservation
$verifyDir = Join-Path $stagingDir 'verify-install'
$setupProc = Start-Process -FilePath $setupExe -ArgumentList @('--silent', "--dir=$verifyDir", '--no-shortcuts', '--no-launch') -Wait -PassThru
if ($setupProc.ExitCode -ne 0) {
    throw "Setup installer silent verification failed (ExitCode=$($setupProc.ExitCode))"
}
if (-not (Test-Path (Join-Path $verifyDir 'PhoneNotify.exe')) -or
    -not (Test-Path (Join-Path $verifyDir 'Uninstall-BluePhoneNotify.ps1')) -or
    -not (Test-Path (Join-Path $verifyDir 'Data\mapping-default.json'))) {
    throw 'Fresh Setup verification directory missing extracted files or seed Data\mapping-default.json'
}

# Verify upgrading over an existing folder replaces PhoneNotify.exe while NEVER overwriting existing Data\mapping-default.json!
$upgradeDir = Join-Path $stagingDir 'verify-upgrade'
New-Item -ItemType Directory -Path (Join-Path $upgradeDir 'Data') -Force | Out-Null
Set-Content -LiteralPath (Join-Path $upgradeDir 'PhoneNotify.exe') -Value 'old-exe' -Encoding UTF8
Set-Content -LiteralPath (Join-Path $upgradeDir 'Data\mapping-default.json') -Value '{"CustomMarker":"preserve-user-keymap"}' -Encoding UTF8
$upgProc = Start-Process -FilePath $setupExe -ArgumentList @('--silent', "--dir=$upgradeDir", '--no-shortcuts', '--no-launch') -Wait -PassThru
if ($upgProc.ExitCode -ne 0) {
    throw "Setup installer upgrade verification failed (ExitCode=$($upgProc.ExitCode))"
}
$preservedJson = (Get-Content -LiteralPath (Join-Path $upgradeDir 'Data\mapping-default.json') -Raw).Trim()
if ($preservedJson -ne '{"CustomMarker":"preserve-user-keymap"}') {
    throw 'Upgrade overwrote existing user Data\mapping-default.json!'
}
if ((Get-Item -LiteralPath (Join-Path $upgradeDir 'PhoneNotify.exe')).Length -lt 1000000) {
    throw 'Upgrade did not replace old PhoneNotify.exe!'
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
