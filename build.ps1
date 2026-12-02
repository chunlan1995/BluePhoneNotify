$ErrorActionPreference = 'Stop'

$requiredDeps = @(
    (Join-Path $PSScriptRoot 'src\scrcpy.zip'),
    (Join-Path $PSScriptRoot 'src\adb.exe'),
    (Join-Path $PSScriptRoot 'src\AdbWinApi.dll'),
    (Join-Path $PSScriptRoot 'src\AdbWinUsbApi.dll')
)
if ($requiredDeps | Where-Object { -not (Test-Path $_) }) {
    & (Join-Path $PSScriptRoot 'scripts\fetch-deps.ps1')
}

$publishOutput = Join-Path $PSScriptRoot 'artifacts\publish'
$testOutput = Join-Path $PSScriptRoot 'artifacts\tests'
$previewOutput = Join-Path $publishOutput 'previews'

dotnet publish (Join-Path $PSScriptRoot 'src\PhoneNotify.csproj') `
    -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:EnableCompressionInSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=None `
    -o $publishOutput
if ($LASTEXITCODE -ne 0) { throw 'Publish failed' }

dotnet build (Join-Path $PSScriptRoot 'tests\PhoneNotify.Tests\PhoneNotify.Tests.csproj') `
    -c Release `
    -o $testOutput
if ($LASTEXITCODE -ne 0) { throw 'Test project build failed' }

& (Join-Path $testOutput 'PhoneNotify.Tests.exe') --preview-out $previewOutput
if ($LASTEXITCODE -ne 0) { throw "Automated tests failed: $testOutput\test-failure.txt" }

Write-Host "构建与自测通过：$publishOutput\PhoneNotify.exe"
Write-Host '退出主程序和投屏后，将此 EXE 复制到项目根目录替换。保留根目录 Data。'
