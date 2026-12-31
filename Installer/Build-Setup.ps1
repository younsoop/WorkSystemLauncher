param([switch]$NoRestore)

$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
$working = Join-Path $project 'obj/setup'
$payload = Join-Path $working 'app'
$output = Join-Path $project 'release/v1.4.10'
$manifest = Join-Path $PSScriptRoot 'Setup.manifest'
$setupSource = Join-Path $PSScriptRoot 'Setup.cs'
$icon = Join-Path $project 'Assets/WorkSystemLauncher.ico'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) { throw '.NET Framework C# compiler was not found.' }
New-Item -ItemType Directory -Force -Path $working, $output | Out-Null

$publishArguments = @(
    'publish', (Join-Path $project 'WorkSystemLauncher.csproj'),
    '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
    '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:EnableCompressionInSingleFile=true', '-p:DebugType=None',
    '-o', $payload
)
if ($env:WORKSYSTEM_SETUP_NUGET_CONFIG) {
    $publishArguments += "-p:RestoreConfigFile=$env:WORKSYSTEM_SETUP_NUGET_CONFIG"
}
if ($NoRestore) { $publishArguments += '--no-restore' }
& dotnet @publishArguments
if ($LASTEXITCODE) { throw 'Application publish failed.' }

$uninstaller = Join-Path $working 'Uninstall.exe'
$setup = Join-Path $output 'WorkSystemLauncher_Setup.exe'
$app = Join-Path $payload 'WorkSystemLauncher.exe'
& $compiler /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 "/win32manifest:$manifest" "/win32icon:$icon" /define:UNINSTALL "/out:$uninstaller" $setupSource
if ($LASTEXITCODE) { throw 'Uninstaller compilation failed.' }
& $compiler /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 "/win32manifest:$manifest" "/win32icon:$icon" "/resource:$app,WorkSystemLauncher.exe" "/resource:$uninstaller,Uninstall.exe" "/out:$setup" $setupSource
if ($LASTEXITCODE) { throw 'Setup compilation failed.' }
Get-Item -LiteralPath $setup
