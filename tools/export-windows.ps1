<#
.SYNOPSIS
  Export the Windows desktop build of the Majik client to dist/windows/Majik.exe.

.DESCRIPTION
  Fetches the pinned portable Godot and .NET Windows x64 export templates through get-godot.ps1.
  Exports headlessly and checks that the package contains the client, engine and .NET runtime.

  -Eos makes a release build with online lobbies through Epic: it requires EOS_SDK_DIR (the folder
  holding SDK/Source and SDK/Bin) and EOS_CREDENTIALS (the path of the RELEASE credentials file),
  builds with them, and copies EOSSDK-Win64-Shipping.dll next to Majik.exe. Each export replaces
  dist/windows after it passes the package checks. Package with tools/release/pack-zip.ps1.
  The build reads the credentials from the file; this script never prints them.
#>
param([switch]$Debug, [switch]$Eos)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if ($Eos) {
    if (-not $env:EOS_SDK_DIR -or -not (Test-Path (Join-Path $env:EOS_SDK_DIR 'SDK/Bin/EOSSDK-Win64-Shipping.dll'))) {
        throw '-Eos needs EOS_SDK_DIR set to the Epic SDK folder (holding SDK/Bin/EOSSDK-Win64-Shipping.dll).'
    }
    if (-not $env:EOS_CREDENTIALS -or -not (Test-Path $env:EOS_CREDENTIALS)) {
        throw '-Eos needs EOS_CREDENTIALS set to the path of the release credentials file (it must exist).'
    }
}
$godot = & (Join-Path $PSScriptRoot 'get-godot.ps1') -ExportTemplates
$dist = (New-Item -ItemType Directory -Force (Join-Path $root 'dist')).FullName
$output = Join-Path $dist 'windows'
$stage = Join-Path $dist ('windows-build-' + [guid]::NewGuid().ToString('N'))
$package = Join-Path $stage 'package'
$previous = Join-Path $stage 'previous'
New-Item -ItemType Directory $package | Out-Null
$replaced = $false
$sdk = $env:EOS_SDK_DIR
$stampCommit = $env:MajikStampCommit
try {
    # Godot starts its own dotnet publish, which inherits this setting.
    $env:MajikStampCommit = 'true'
    # The game project adds Epic's managed and native code whenever the SDK variable is set.
    if (-not $Eos) { $env:EOS_SDK_DIR = $null }
    dotnet build (Join-Path $root 'Majik.Client.sln') -c Release --source https://api.nuget.org/v3/index.json
    if ($LASTEXITCODE -ne 0) { throw 'build failed' }

    # Godot needs this gitignored solution to publish the managed game project.
    $gameSln = Join-Path $root 'game/Majik.Client.Game.sln'
    if (-not (Test-Path $gameSln)) {
        dotnet new sln --name Majik.Client.Game --output (Join-Path $root 'game') --format sln | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'could not create game/Majik.Client.Game.sln' }
        dotnet sln $gameSln add (Join-Path $root 'game/Majik.Client.Game.csproj') | Out-Null
        if ($LASTEXITCODE -ne 0) {
            Remove-Item -LiteralPath $gameSln
            throw 'could not add the game project to game/Majik.Client.Game.sln'
        }
    }

    $mode = if ($Debug) { '--export-debug' } else { '--export-release' }
    & $godot --headless --path (Join-Path $root 'game') $mode 'Windows Desktop' (Join-Path $package 'Majik.exe')
    if ($LASTEXITCODE -ne 0) { throw "Godot export failed (exit $LASTEXITCODE)." }

    # Godot can report success even if its .NET publish failed. Check this export's files before
    # making it available to pack-zip.ps1.
    $data = 'data_Majik.Client.Game_windows_x86_64'
    $required = 'Majik.exe', 'Majik.pck', "$data/Majik.Client.Game.dll", "$data/Majik.Core.dll",
        "$data/Majik.Core.Api.dll", "$data/Majik.Bot.dll", "$data/Majik.DefinitionPack.dll",
        "$data/hostfxr.dll", "$data/hostpolicy.dll", "$data/coreclr.dll", "$data/System.Private.CoreLib.dll"
    if ($Eos) { $required += "$data/Majik.Client.Online.Eos.dll" }
    foreach ($file in $required) {
        if (-not (Test-Path -LiteralPath (Join-Path $package $file) -PathType Leaf)) {
            throw "Windows export is incomplete: missing $file. See the Godot export output above."
        }
    }

    foreach ($file in 'tools/release/README.txt', 'LICENSE', 'NOTICE') {
        Copy-Item -LiteralPath (Join-Path $root $file) -Destination $package
    }
    if ($Eos) {
        Copy-Item -LiteralPath (Join-Path $env:EOS_SDK_DIR 'SDK/Bin/EOSSDK-Win64-Shipping.dll') -Destination $package
    }

    if (Test-Path -LiteralPath $output) { [IO.Directory]::Move($output, $previous) }
    try {
        [IO.Directory]::Move($package, $output)
    } catch {
        if (Test-Path -LiteralPath $previous) { [IO.Directory]::Move($previous, $output) }
        throw
    }
    $replaced = $true
    Write-Host "Windows x64 export ready: $output"
} finally {
    $env:MajikStampCommit = $stampCommit
    $env:EOS_SDK_DIR = $sdk
    # If rollback itself failed, keep the previous package in the staging directory.
    if ($replaced -or -not (Test-Path -LiteralPath $previous)) {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
}
