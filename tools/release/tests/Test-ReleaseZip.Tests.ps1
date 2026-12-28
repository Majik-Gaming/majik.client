<#
.SYNOPSIS
  Checks for tools/release/Test-ReleaseZip.ps1 against hand-made zips: every refusal case and the
  good zips. Plain script (no Pester): exits 1 if any case misbehaves. Needs no SDK, no gh.
#>
$ErrorActionPreference = 'Stop'
$checker = Join-Path (Split-Path -Parent $PSScriptRoot) 'Test-ReleaseZip.ps1'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$Notice = 'Magic: The Gathering is a trademark of Wizards of the Coast. Majik is not affiliated with, endorsed by or sponsored by Wizards of the Coast.'
$Licences = "Copyright (c) 2018 - Present, Zach Halpern`n`nPermission is hereby granted, free of charge"
$work = Join-Path ([System.IO.Path]::GetTempPath()) ("majik-zip-tests-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $work | Out-Null

function New-TestZip([string]$Name, [hashtable]$Files) {
    $path = Join-Path $work "$Name.zip"
    $zip = [System.IO.Compression.ZipFile]::Open($path, 'Create')
    try {
        foreach ($k in $Files.Keys) {
            $e = $zip.CreateEntry($k)
            $w = New-Object System.IO.StreamWriter($e.Open())
            try { $w.Write($Files[$k]) } finally { $w.Dispose() }
        }
    } finally { $zip.Dispose() }
    $path
}

$data = 'data_Majik.Client.Game_windows_x86_64'
$engine = 'Majik.Core.dll', 'Majik.Core.Api.dll', 'Majik.Bot.dll', 'Majik.DefinitionPack.dll'
$alpha = @{ 'README.txt' = $Notice; 'LICENSE' = 'x'; 'NOTICE' = $Licences; 'Majik.exe' = 'x'; 'Majik.pck' = 'x' }
foreach ($dll in $engine) { $alpha["$data/$dll"] = 'x' }
$epic = $alpha + @{ 'EOSSDK-Win64-Shipping.dll' = 'x'; 'EPIC-TERMS.txt' = 'x'; 'PRIVACY.txt' = 'x'
                    'ThirdPartyNotices/EOS/ThirdPartySoftwareNotice.txt' = 'x' }
function With([hashtable]$h, [hashtable]$more) { $c = $h.Clone(); foreach ($k in $more.Keys) { $c[$k] = $more[$k] }; $c }
function Without([hashtable]$h, [string]$key) { $c = $h.Clone(); $c.Remove($key); $c }

# name -> zip, expected to be accepted ($true) or refused ($false)
$cases = [ordered]@{
    'good: alpha zip without Epic'        = @((New-TestZip alpha $alpha), $true)
    'good: Epic zip with every file'      = @((New-TestZip epic $epic), $true)
    'refuse: README lacks the notice'     = @((New-TestZip nonotice (With $alpha @{ 'README.txt' = 'hello' })), $false)
    'refuse: NOTICE lacks the MTGJSON notice' = @((New-TestZip nomtgjson (With $alpha @{ 'NOTICE' = 'x' })), $false)
    'refuse: no NOTICE'                   = @((New-TestZip nolicences (Without $alpha 'NOTICE')), $false)
    'refuse: no README'                   = @((New-TestZip noreadme (Without $alpha 'README.txt')), $false)
    'refuse: Epic zip lacks EPIC-TERMS'   = @((New-TestZip noterms (Without $epic 'EPIC-TERMS.txt')), $false)
    'refuse: Epic zip lacks PRIVACY'      = @((New-TestZip noprivacy (Without $epic 'PRIVACY.txt')), $false)
    'refuse: Epic DLL only in data_* without terms' = @((New-TestZip nesteddll ($alpha + @{ 'data_Majik.Client.Game_windows_x86_64/EOSSDK-Win64-Shipping.dll' = 'x' })), $false)
    'good: Epic DLL beside Majik.exe and in data_*' = @((New-TestZip epicboth ($epic + @{ 'data_Majik.Client.Game_windows_x86_64/EOSSDK-Win64-Shipping.dll' = 'x' })), $true)
    'refuse: Epic zip lacks EOS notices'  = @((New-TestZip nonotices (Without $epic 'ThirdPartyNotices/EOS/ThirdPartySoftwareNotice.txt')), $false)
    'refuse: eos-release.json inside'     = @((New-TestZip credjson ($epic + @{ 'eos-release.json' = '{}' })), $false)
    'refuse: nested eos-dev.json inside'  = @((New-TestZip credjson2 ($epic + @{ 'data/eos-dev.json' = '{}' })), $false)
    'refuse: EosCredentials file inside'  = @((New-TestZip credcs (With $epic @{ 'EosCredentials.g.cs' = 'x' })), $false)
    'refuse: credentials in a non-Epic zip' = @((New-TestZip credplain ($alpha + @{ 'eos-dev.json' = '{}' })), $false)
}
foreach ($dll in $engine) { $cases["refuse: missing $dll"] = @((New-TestZip "missing-$dll" (Without $alpha "$data/$dll")), $false) }

$failed = 0
foreach ($name in $cases.Keys) {
    $zip, $expectOk = $cases[$name]
    $ok = $true; $why = ''
    try { & $checker -Zip $zip | Out-Null } catch { $ok = $false; $why = $_.Exception.Message }
    if (-not $ok -and $why -notlike 'Refused:*') { "FAIL  $name (not a refusal: $why)"; $failed++; continue }
    if ($ok -eq $expectOk) { "PASS  $name" + $(if (-not $ok) { "  ($why)" }) }
    else { "FAIL  $name (accepted=$ok)"; $failed++ }
}
Remove-Item -Recurse -Force $work
if ($failed) { "$failed case(s) failed."; exit 1 }
"All $($cases.Count) cases behave."
