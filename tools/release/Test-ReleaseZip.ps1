<#
.SYNOPSIS
  Checks a release zip before it is published. Throws "Refused: ..." on the first problem.

.DESCRIPTION
  Every zip includes the engine DLLs under the Windows data folder. README.txt carries the Wizards
  of the Coast trademark notice, NOTICE carries MTGJSON's MIT notice, and no Epic credentials file
  is inside (any eos-*.json, any EosCredentials* file, at any depth).
  A zip with the Epic native library (EOSSDK-Win64-Shipping.dll) also needs the end-user terms that
  disclaim Epic (EPIC-TERMS.txt), the privacy notice (PRIVACY.txt) and the SDK's third-party notices
  (ThirdPartyNotices/EOS/ with at least one file). Used by publish-release.ps1; tested by
  tools/release/tests/Test-ReleaseZip.Tests.ps1.
#>
param([Parameter(Mandatory)][string]$Zip)
$ErrorActionPreference = 'Stop'
$Notice = 'Magic: The Gathering is a trademark of Wizards of the Coast. Majik is not affiliated with, endorsed by or sponsored by Wizards of the Coast.'
function Get-Flat([string]$text) { ($text -replace '\s+', ' ').Trim() }

Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [System.IO.Compression.ZipFile]::OpenRead((Resolve-Path $Zip).Path)
try {
    $names = @($archive.Entries | ForEach-Object { $_.FullName })
    $entry = $archive.Entries | Where-Object { $_.FullName -eq 'README.txt' } | Select-Object -First 1
    if (-not $entry) { throw "Refused: README.txt is missing from $Zip." }
    $reader = New-Object System.IO.StreamReader($entry.Open())
    try { $readme = $reader.ReadToEnd() } finally { $reader.Dispose() }
    $licences = ''
    $entry = $archive.Entries | Where-Object { $_.FullName -eq 'NOTICE' } | Select-Object -First 1
    if ($entry) {
        $reader = New-Object System.IO.StreamReader($entry.Open())
        try { $licences = $reader.ReadToEnd() } finally { $reader.Dispose() }
    }
} finally { $archive.Dispose() }

if (-not (Get-Flat $readme).Contains($Notice)) {
    throw "Refused: README.txt in $Zip lacks the trademark notice. Fix tools/release/README.txt and re-export."
}
$flatLicences = Get-Flat $licences
if (-not ($flatLicences.Contains('Copyright (c) 2018 - Present, Zach Halpern') -and $flatLicences.Contains('Permission is hereby granted'))) {
    throw "Refused: NOTICE in $Zip lacks MTGJSON's MIT notice. Keep it in NOTICE and re-export."
}
$flat = @($names | ForEach-Object { $_.Replace([string][char]92, '/') })
$data = 'data_Majik.Client.Game_windows_x86_64'
foreach ($dll in 'Majik.Core.dll', 'Majik.Core.Api.dll', 'Majik.Bot.dll', 'Majik.DefinitionPack.dll') {
    if ($flat -notcontains "$data/$dll") { throw "Refused: $Zip is missing $data/$dll." }
}
$leaf = { param($n) $n.TrimEnd('/').Split('/')[-1] }
$creds = @($flat | Where-Object { $l = & $leaf $_; $l -like 'eos-*.json' -or $l -like 'EosCredentials*' })
if ($creds) { throw "Refused: $Zip contains Epic credentials file(s): $($creds -join ', '). Credentials are compiled in, never shipped as files." }

$epic = @($flat | Where-Object { (& $leaf $_) -eq 'EOSSDK-Win64-Shipping.dll' })
if ($epic) {
    foreach ($req in 'EPIC-TERMS.txt', 'PRIVACY.txt') {
        if ($flat -notcontains $req) { throw "Refused: $Zip ships the Epic SDK but lacks $req (EOS Developer Agreement 3.1(c); see release/)." }
    }
    if (-not ($flat | Where-Object { $_ -like 'ThirdPartyNotices/EOS/*' -and -not $_.EndsWith('/') })) {
        throw "Refused: $Zip ships the Epic SDK but has no ThirdPartyNotices/EOS/ files."
    }
    "OK: $Zip (Epic build: terms, privacy and SDK notices present, no credentials files)."
} else {
    "OK: $Zip (no Epic SDK: notice present, no credentials files)."
}
