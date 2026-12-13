<#
.SYNOPSIS
  Puts the pinned Godot (4.7.2-stable, .NET edition, portable) under tools/godot/.

.DESCRIPTION
  tools/godot/ is gitignored. Nothing is installed system-wide.
  -From <dir>   link an existing unzipped Godot_v4.7.2-stable_mono_win64 folder instead of
                downloading (a directory junction, so nothing is copied).
  Without -From the official zip is downloaded from the Godot GitHub release and unzipped.
  An empty "_sc_" file next to the executable keeps editor data self-contained.
  -ExportTemplates also fetches the matching .NET Windows x64 release and debug templates.
  The script returns the path of the Godot console executable.
#>
param(
    [string]$From,
    [switch]$ExportTemplates
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$version = '4.7.2-stable'
$name = "Godot_v${version}_mono_win64"
$root = Join-Path $PSScriptRoot 'godot'
$target = Join-Path $root $name
$exe = Join-Path $target "${name}_console.exe"

function Get-GodotArchive([string]$Path, [string]$Sha256) {
    $asset = Split-Path -Leaf $Path
    $url = "https://github.com/godotengine/godot/releases/download/$version/$asset"
    Write-Host "Downloading $url"
    curl.exe -q --fail --silent --show-error --location --proto '=https' --proto-redir '=https' --output $Path $url
    if ($LASTEXITCODE -ne 0) { throw "Download failed: $asset (curl exit $LASTEXITCODE)." }
    if ((Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ne $Sha256) {
        throw "SHA-256 mismatch for $asset."
    }
}

if (Test-Path -LiteralPath $exe -PathType Leaf) {
    Write-Host "Godot already present: $exe"
} elseif ($From) {
    $source = (Resolve-Path -LiteralPath $From).Path
    if (-not (Test-Path -LiteralPath (Join-Path $source "${name}_console.exe") -PathType Leaf)) {
        throw "No ${name}_console.exe in $source"
    }
    New-Item -ItemType Directory -Force $root | Out-Null
    if (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target -Force -Recurse }
    New-Item -ItemType Junction -Path $target -Target $source | Out-Null
    Write-Host "Linked $target -> $source"
} else {
    New-Item -ItemType Directory -Force $root | Out-Null
    $download = Join-Path $root ('editor-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory $download | Out-Null
    $zip = Join-Path $download "$name.zip"
    try {
        # Digests are from the official Godot 4.7.2-stable GitHub release assets.
        Get-GodotArchive $zip 'a2a48473a7414c5f19fab690518caebb738c09ef9601f6bd2388676a7f53b3c0'
        Expand-Archive -LiteralPath $zip -DestinationPath $root -Force
    } finally {
        if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip }
        Remove-Item -LiteralPath $download
    }
    New-Item -ItemType File -Force (Join-Path $target '_sc_') | Out-Null
    Write-Host "Godot ready: $exe"
}

if ($ExportTemplates) {
    $templateVersion = $version.Replace('-', '.') + '.mono'
    $templates = Join-Path $target "editor_data/export_templates/$templateVersion"
    $marker = Join-Path $target '_sc_'
    if (-not (Test-Path -LiteralPath $marker -PathType Leaf)) { New-Item -ItemType File $marker | Out-Null }
    $files = 'version.txt', 'windows_release_x86_64.exe', 'windows_release_x86_64_console.exe',
        'windows_debug_x86_64.exe', 'windows_debug_x86_64_console.exe'
    $missing = $files | Where-Object {
        $cached = Get-Item -LiteralPath (Join-Path $templates $_) -ErrorAction SilentlyContinue
        -not $cached -or $cached.PSIsContainer -or $cached.Length -eq 0
    }

    if ($missing -or (Get-Content -LiteralPath (Join-Path $templates 'version.txt') -Raw).Trim() -ne $templateVersion) {
        $archiveName = "Godot_v${version}_mono_export_templates.tpz"
        $stage = Join-Path $root ('templates-' + [guid]::NewGuid().ToString('N'))
        $zip = Join-Path $stage $archiveName
        New-Item -ItemType Directory $stage | Out-Null
        try {
            Get-GodotArchive $zip '92f8681e349ef1f90891b792da95e3b2b0bd1ed610b78018c58feb2d87e15a9d'
            Add-Type -AssemblyName System.IO.Compression.FileSystem
            $archive = [IO.Compression.ZipFile]::OpenRead($zip)
            try {
                foreach ($file in $files) {
                    $entry = $archive.GetEntry("templates/$file")
                    if (-not $entry -or $entry.Length -eq 0) { throw "Missing template entry: templates/$file" }
                    [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $stage $file))
                }
            } finally { $archive.Dispose() }
            if ((Get-Content -LiteralPath (Join-Path $stage 'version.txt') -Raw).Trim() -ne $templateVersion) {
                throw "The template archive does not match Godot $templateVersion."
            }
            New-Item -ItemType Directory -Force $templates | Out-Null
            foreach ($file in $files) {
                Move-Item -LiteralPath (Join-Path $stage $file) -Destination $templates -Force
            }
        } finally {
            Get-ChildItem -LiteralPath $stage -File | Remove-Item -Force
            Remove-Item -LiteralPath $stage
        }
        Write-Host "Windows x64 export templates ready: $templates"
    } else {
        Write-Host "Windows x64 export templates already present: $templates"
    }
}

$exe
