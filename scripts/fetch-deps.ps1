param(
    [switch]$Force,
    [string]$ScrcpyVersion = '5.0.1'
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path $PSScriptRoot -Parent
$srcDir = Join-Path $repoRoot 'src'
$zipPath = Join-Path $srcDir 'scrcpy.zip'
$url = "https://github.com/Genymobile/scrcpy/releases/download/v$ScrcpyVersion/scrcpy-win64-v$ScrcpyVersion.zip"
$expectedSha256 = 'B12A2C4EE8BE317422451FC7DCF8EE20A71B5EA7EF9AD73DDD825A25316227A5'

New-Item -ItemType Directory -Force -Path $srcDir | Out-Null

$needDownload = $Force -or -not (Test-Path $zipPath)
if (-not $needDownload -and $ScrcpyVersion -eq '5.0.1') {
    $actualHash = (Get-FileHash -Path $zipPath -Algorithm SHA256).Hash
    if ($actualHash -ne $expectedSha256) {
        Write-Host "Existing src/scrcpy.zip hash mismatch ($actualHash); re-downloading..."
        $needDownload = $true
    }
}

if ($needDownload) {
    $tmpPath = "$zipPath.tmp"
    if (Test-Path $tmpPath) { Remove-Item -Path $tmpPath -Force }
    Write-Host "Downloading scrcpy v$ScrcpyVersion from $url ..."
    try {
        Invoke-WebRequest -Uri $url -OutFile $tmpPath -UseBasicParsing
        if ($ScrcpyVersion -eq '5.0.1') {
            $downloadedHash = (Get-FileHash -Path $tmpPath -Algorithm SHA256).Hash
            if ($downloadedHash -ne $expectedSha256) {
                throw "SHA-256 verification failed for scrcpy v$ScrcpyVersion. Expected: $expectedSha256, Actual: $downloadedHash"
            }
        }
        Move-Item -Path $tmpPath -Destination $zipPath -Force
        Write-Host "Saved verified archive to src/scrcpy.zip"
    }
    finally {
        if (Test-Path $tmpPath) { Remove-Item -Path $tmpPath -Force -ErrorAction SilentlyContinue }
    }
}
else {
    Write-Host "src/scrcpy.zip already present and verified."
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
$adbFiles = @('adb.exe', 'AdbWinApi.dll', 'AdbWinUsbApi.dll')
$prefix = "scrcpy-win64-v$ScrcpyVersion/"

$zip = [System.IO.Compression.ZipFile]::OpenRead($zipPath)
try {
    foreach ($fileName in $adbFiles) {
        $destPath = Join-Path $srcDir $fileName
        if (-not $Force -and (Test-Path $destPath)) {
            continue
        }

        $entryName = "$prefix$fileName"
        $entry = $zip.GetEntry($entryName)
        if (-not $entry) {
            throw "Entry '$entryName' not found in $zipPath"
        }

        $tmpDest = "$destPath.tmp"
        try {
            [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $tmpDest, $true)
            Move-Item -Path $tmpDest -Destination $destPath -Force
            Write-Host "Extracted src/$fileName"
        }
        finally {
            if (Test-Path $tmpDest) { Remove-Item -Path $tmpDest -Force -ErrorAction SilentlyContinue }
        }
    }
}
finally {
    $zip.Dispose()
}

Write-Host 'Dependencies ready.'
