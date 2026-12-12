# Builds MwbSetup.exe with everything it installs embedded as payload.zip: the committed repo files (git archive HEAD),
# MwbSettings.exe and the Stream Deck plugin. Uses the .NET SDK in ..\dotnet (apply.ps1 installs it).
#   .\setup\build.ps1 [-OutDir <folder>]    default: setup\out
param([string]$OutDir = (Join-Path $PSScriptRoot 'out'))

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$dotnet = Join-Path $root 'dotnet\dotnet.exe'
$work = Join-Path $PSScriptRoot 'obj\payload'
$files = Join-Path $work 'files'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'

function Build([string]$project, [string]$out) {
    & $dotnet build (Join-Path $root $project) -c Release -nologo -v:quiet -o $out
    if ($LASTEXITCODE -ne 0) { throw "Building $project failed." }
}

if (Test-Path $work) { Remove-Item -Recurse -Force $work }
New-Item -ItemType Directory -Force $files | Out-Null

# The repo as committed, so the payload matches a real version.
$tar = Join-Path $work 'repo.zip'
git -C $root archive --format=zip -o $tar HEAD
if ($LASTEXITCODE -ne 0) { throw 'git archive failed.' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::ExtractToDirectory($tar, $files)
Remove-Item $tar

Build 'settingsgui\MwbSettings.csproj' (Join-Path $work 'settingsgui')
Build 'streamdeck\MwbToggle.csproj' (Join-Path $work 'streamdeck')
Copy-Item (Join-Path $work 'settingsgui\MwbSettings.exe') $files

$plugin = Join-Path $files 'streamdeck-plugin\com.colin.mwbtoggle.sdPlugin'
New-Item -ItemType Directory -Force $plugin | Out-Null
Copy-Item (Join-Path $work 'streamdeck\MwbToggle.exe'), (Join-Path $work 'streamdeck\MwbToggle.exe.config'), (Join-Path $root 'streamdeck\manifest.json') $plugin
& (Join-Path $root 'streamdeck\make-icons.ps1') -OutDir (Join-Path $plugin 'imgs')

$payload = Join-Path $PSScriptRoot 'payload.zip'
if (Test-Path $payload) { Remove-Item $payload }
[IO.Compression.ZipFile]::CreateFromDirectory($files, $payload)

Build 'setup\MwbSetup.csproj' $OutDir
& $dotnet build-server shutdown | Out-Null
"Built $(Join-Path $OutDir 'MwbSetup.exe') ($([math]::Round((Get-Item (Join-Path $OutDir 'MwbSetup.exe')).Length / 1KB)) KB)."
