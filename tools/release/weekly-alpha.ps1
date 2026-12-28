<#
.SYNOPSIS
  The weekly alpha's gates in one command: runs them in order, stops at the first failure, writes a
  report and prints the commands to publish. It never publishes.

.DESCRIPTION
  Gates, in order (each reuses the repository's own command; nothing is re-implemented here):
    preflight     the engine checkout (sibling ../majik.core) and this checkout are both at origin/main,
                  clean, Godot is present, and game/export_presets.cfg carries the version to release.
    build         dotnet restore + build of Majik.Client.sln against that engine.
    tests         every test project except Category=FullGame, as CI runs them, each through
                  ../majik.core/tools/test-slot.ps1 (at most 3 test runs on this PC).
    sweep         the whole-game sweep (Category=FullGame): every deck pair played by the scripted player,
                  and every prompt checked against what the screen makes clickable (PromptReach, #93).
    click-games   tools/click-games.ps1: full games where every answer is performed only by an on-screen
                  control, for the decks a player can pick (60-card and Commander) and one imported list.
    visual-quick  tools/visual-check.ps1 -Quick -NoBuild.
  The first failure stops the run and names the gate and the command that re-runs it. After a full
  pass the report ends with the exact tools/release/publish-release.ps1 command for the version it
  checked. There is no switch that publishes, and no code in this script that does.

  Output: artifacts/weekly-alpha/<time>/ (gitignored): report.md, release-notes-<tag>.md, logs/<gate>.log.
  The report has no local paths and no card images; visual-check screenshots stay in artifacts/.

.PARAMETER Version
  The version being released, e.g. 0.2.0-alpha.7. Default: the alpha after the newest vX-alpha.N tag on origin.
.PARAMETER Summary
  The words after "(Windows):" in the release title the printed command carries.
.PARAMETER Gate
  Run only these gates (preflight always runs). A partial run prints no publish command.
.PARAMETER Rehearsal
  Lets the preflight pass on a checkout that is not main or not clean, to try the script on a branch.
  The report says so and is not a release candidate.
.EXAMPLE
  tools/release/weekly-alpha.ps1
  tools/release/weekly-alpha.ps1 -Gate click-games     # re-run one gate after a fix
#>
[CmdletBinding()]
param(
    [string]$Version,
    [string]$Summary = 'weekly alpha',
    [string[]]$Gate = @(),
    [int]$Seeds = 5,
    [int]$CommanderSeeds = 1,
    [string]$OutDir,
    [switch]$Rehearsal
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'WeeklyAlpha.Lib.ps1')

$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$engine = Join-Path (Split-Path -Parent $repo) 'majik.core'   # the sibling layout (Directory.Build.props)
$pwsh = (Get-Process -Id $PID).Path
$sln = Join-Path $repo 'Majik.Client.sln'
$nuget = 'https://api.nuget.org/v3/index.json'
$godotExe = Join-Path $repo 'tools/godot/Godot_v4.7.2-stable_mono_win64/Godot_v4.7.2-stable_mono_win64_console.exe'
$listDecks = Join-Path $repo 'tools/ListDecks/bin/Debug/net10.0/Majik.Client.ListDecks.exe'
$Gate = @($Gate | ForEach-Object { $_ -split ',' } | Where-Object { $_ })
$known = 'preflight', 'build', 'tests', 'sweep', 'click-games', 'visual-quick'
foreach ($g in $Gate) { if ($g -notin $known) { throw "Unknown gate '$g'. Gates: $($known -join ', ')." } }

if (-not $OutDir) { $OutDir = Join-Path $repo ("artifacts/weekly-alpha/" + (Get-Date -Format 'yyyyMMdd-HHmmss')) }
New-Item -ItemType Directory -Force $OutDir | Out-Null
$OutDir = (Resolve-Path $OutDir).Path
$logs = Join-Path $OutDir 'logs'
function Get-Log([string]$name) { Join-Path $logs "$name.log" }
# A path as the commands in the report want it: relative to this checkout when it is inside it.
function Get-DisplayPath([string]$path) {
    $full = [IO.Path]::GetFullPath($path); $root = [IO.Path]::GetFullPath($repo).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
    if ($full.StartsWith($root, [StringComparison]::OrdinalIgnoreCase)) { $full.Substring($root.Length) -replace '\\', '/' } else { $full }
}

$ctx = @{
    LogDir = $logs; Rehearsal = [bool]$Rehearsal; Date = (Get-Date -Format 'yyyy-MM-dd HH:mm'); Version = $null; Decks = $null
    ClientCommit = '(unknown)'; ClientCommitShort = ''; ClientCommitFull = ''; EngineCommit = '(unknown)'; EngineCommitShort = ''; Publish = $null
}
$rerun = { param($name) "tools/release/weekly-alpha.ps1 -Gate $name" + $(if ($Rehearsal) { ' -Rehearsal' }) }

function Get-Git([string]$dir, [string[]]$gitArgs) {
    $out = @(& git -C $dir @gitArgs 2>&1 | ForEach-Object { "$_" })
    if ($LASTEXITCODE -ne 0) { throw "git $($gitArgs -join ' ') failed in $(Split-Path -Leaf $dir): $($out -join ' ')" }
    $out
}
function Get-GitLine([string]$dir, [string[]]$gitArgs) { @(Get-Git $dir $gitArgs)[0] }
function Get-PlayableDecks {
    if (-not (Test-Path $listDecks)) { return $null }
    (& $listDecks | ConvertFrom-Json)
}

# One test project through the slot wrapper (never a bare dotnet test).
function Invoke-TestProject([string]$project, [string]$filter, [string]$logName) {
    $slot = Join-Path $engine 'tools/test-slot.ps1'
    Invoke-Logged (Get-Log $logName) $pwsh @('-NoProfile', '-File', $slot, '--', 'dotnet', 'test', $project, '--no-build', '--filter', $filter, '-nologo')
}

$gates = @(
    @{ Name = 'preflight'; Title = 'checkouts at origin/main, clean, Godot present, export version'; Rerun = (& $rerun 'preflight'); Run = {
            $problems = [System.Collections.Generic.List[string]]::new()
            if (-not (Test-Path (Join-Path $engine 'tools/test-slot.ps1'))) { throw "The engine checkout (sibling '../majik.core') is missing or has no tools/test-slot.ps1." }
            if (-not (Test-Path $godotExe)) { $problems.Add('Godot is missing: run tools/get-godot.ps1.') }
            foreach ($dir in $repo, $engine) { Get-Git $dir @('fetch', '--quiet', 'origin', 'main') | Out-Null }
            $ctx.ClientCommitFull = (Get-GitLine $repo @('rev-parse', 'HEAD'))
            $ctx.EngineCommitFull = (Get-GitLine $engine @('rev-parse', 'HEAD'))
            $ctx.ClientCommitShort = $ctx.ClientCommitFull.Substring(0, 9); $ctx.EngineCommitShort = $ctx.EngineCommitFull.Substring(0, 9)
            $ctx.ClientCommit = "$($ctx.ClientCommitShort) ($((Get-GitLine $repo @('log', '-1', '--format=%s'))))"
            $ctx.EngineCommit = "$($ctx.EngineCommitShort) ($((Get-GitLine $engine @('log', '-1', '--format=%s'))))"
            $notes = [System.Collections.Generic.List[string]]::new()
            foreach ($c in @(@('client', $repo), @('engine', $engine))) {
                $tip = (Get-GitLine $c[1] @('rev-parse', 'origin/main')); $head = (Get-GitLine $c[1] @('rev-parse', 'HEAD'))
                if ($head -ne $tip) { $problems.Add("The $($c[0]) checkout is not at origin/main ($($head.Substring(0, 9)) vs $($tip.Substring(0, 9))): check out origin/main.") }
                if (Get-Git $c[1] @('status', '--porcelain', '--untracked-files=no')) { $problems.Add("The $($c[0]) checkout has uncommitted changes.") }
            }
            if (-not $Version) {
                $tags = @(Get-Git $repo @('ls-remote', '--tags', '--refs', 'origin', 'v*') | ForEach-Object { ($_ -split "`t")[1] -replace '^refs/tags/', '' })
                $ctx.Version = Get-NextAlphaVersion $tags
            }
            else { $ctx.Version = ConvertTo-AlphaVersion $Version }
            $cfg = Get-Content -Raw (Join-Path $repo 'game/export_presets.cfg')
            foreach ($key in 'file_version', 'product_version') {
                if ($cfg -notmatch "application/$key=`"([^`"]*)`"" -or $Matches[1] -ne $ctx.Version.FileVersion) {
                    $problems.Add("game/export_presets.cfg application/$key is not $($ctx.Version.FileVersion) (the version for $($ctx.Version.Tag)): merge the version bump first.")
                }
            }
            $notes.Add("version to release: $($ctx.Version.Tag) (export version $($ctx.Version.FileVersion))")
            if ($problems.Count -gt 0 -and $Rehearsal) {
                foreach ($p in $problems) { $notes.Add("rehearsal, would block a release: $p") }
                return @{ Passed = $true; Summary = "rehearsal: $($problems.Count) problem(s) tolerated"; Details = $notes }
            }
            if ($problems.Count -gt 0) { return @{ Passed = $false; Summary = ($problems -join ' '); Details = $notes } }
            @{ Passed = $true; Summary = ''; Details = $notes }
        } }
    @{ Name = 'build'; Title = 'dotnet restore + build Majik.Client.sln against engine main'; Rerun = (& $rerun 'build'); Run = {
            $a = Invoke-Logged (Get-Log 'build') 'dotnet' @('restore', $sln, '--source', $nuget)
            if ($a.Code -ne 0) { return @{ Passed = $false; Summary = "dotnet restore exit $($a.Code)" } }
            $b = Invoke-Logged (Get-Log 'build') 'dotnet' @('build', $sln, '--no-restore', '-nologo', '-p:MajikStampCommit=true')
            if ($b.Code -ne 0) { return @{ Passed = $false; Summary = "dotnet build exit $($b.Code)"; Details = @($b.Lines | Where-Object { $_ -match ': error ' } | Select-Object -Unique -First 5) } }
            $ctx.Decks = Get-PlayableDecks
            @{ Passed = $true; Summary = ''; Details = @("dotnet build Majik.Client.sln --no-restore: 0 errors") }
        } }
    @{ Name = 'tests'; Title = 'every test project, Category!=FullGame, through test-slot'; Rerun = (& $rerun 'tests'); Run = {
            $details = @(); $total = 0
            # The test projects of the solution (CI runs the solution; the Epic tests are not in it).
            $projects = @(& dotnet sln $sln list | Where-Object { $_ -match '^tests[\\/].*\.csproj$' } | Sort-Object)
            if ($projects.Count -eq 0) { return @{ Passed = $false; Summary = 'no test project found in Majik.Client.sln' } }
            foreach ($rel in $projects) {
                $csproj = Join-Path $repo $rel
                $proj = [pscustomobject]@{ Name = [IO.Path]::GetFileNameWithoutExtension($rel) }
                $r = Invoke-TestProject $csproj 'Category!=FullGame' 'tests'
                $s = Read-TestSummary $r.Lines
                if ($r.Code -ne 0) { return @{ Passed = $false; Summary = "$($proj.Name): dotnet test exit $($r.Code)$(if ($s) { ", $($s.Failed) failed" })"; Details = $details } }
                $details += "$($proj.Name): $(if ($s) { "$($s.Passed) passed, $($s.Skipped) skipped" } else { 'exit 0' })"
                if ($s) { $total += $s.Passed }
            }
            @{ Passed = $true; Summary = "$total tests passed"; Details = $details }
        } }
    @{ Name = 'sweep'; Title = 'whole-game sweep (Category=FullGame): every deck pair, every prompt answerable on screen'; Rerun = (& $rerun 'sweep'); Run = {
            $csproj = Join-Path $repo 'tests/Majik.Client.Session.Tests/Majik.Client.Session.Tests.csproj'
            $r = Invoke-TestProject $csproj 'Category=FullGame' 'sweep'
            $s = Read-TestSummary $r.Lines
            if ($r.Code -ne 0) { return @{ Passed = $false; Summary = "dotnet test exit $($r.Code)$(if ($s) { ", $($s.Failed) failed of $($s.Total)" })" } }
            if (-not $s -or $s.Passed -eq 0) { return @{ Passed = $false; Summary = 'the sweep ran no test (a filter that matches nothing passes, so this is a failure)' } }
            @{ Passed = $true; Summary = "$($s.Passed) tests passed, $($s.Skipped) skipped (known engine defects)"; Details = @("Majik.Client.Session.Tests --filter Category=FullGame: $($s.Passed) passed, $($s.Skipped) skipped") }
        } }
    @{ Name = 'click-games'; Title = 'tools/click-games.ps1: games answered only by on-screen controls, for each pickable deck and an imported list'; Rerun = (& $rerun 'click-games'); Run = {
            $decks = Get-PlayableDecks
            if (-not $decks) { return @{ Passed = $false; Summary = 'the deck lister is not built: run the build gate' } }
            $ctx.Decks = $decks
            if (@($decks.decks).Count + @($decks.commanderDecks).Count -eq 0) { return @{ Passed = $false; Summary = 'no deck is available to a player' } }
            $script = Join-Path $repo 'tools/click-games.ps1'
            $all = [System.Collections.Generic.List[string]]::new(); $details = @(); $played = $false
            $runs = @()
            foreach ($pair in Get-DeckPairs @($decks.decks)) { $runs += , @{ Label = "60-card $($pair -join ' vs ')"; Args = @('-Decks', ($pair -join ','), '-Seeds', $Seeds) } }
            foreach ($pair in Get-DeckPairs @($decks.commanderDecks)) { $runs += , @{ Label = "Commander $($pair -join ' vs ')"; Args = @('-Decks', ($pair -join ','), '-Seeds', $CommanderSeeds, '-Format', 'commander', '-TimeoutS', 300) } }
            $sample = Join-Path $repo 'tools/sample-decks/burn-moxfield.txt'
            if ((Test-Path $sample) -and @($decks.decks).Count -gt 0) { $runs += , @{ Label = 'imported list (tools/sample-decks/burn-moxfield.txt)'; Args = @('-Decks', @($decks.decks)[0], '-Seeds', 1, '-Import', $sample) } }
            foreach ($run in $runs) {
                $r = Invoke-Logged (Get-Log 'click-games') $pwsh (@('-NoProfile', '-File', $script, '-NoBuild') + $run.Args)
                $all.AddRange([string[]]$r.Lines)
                $parsed = Read-ClickGamesOutput $r.Lines
                $details += "$($run.Label): $(@($parsed.Games | Where-Object Passed).Count) of $(@($parsed.Games).Count) games passed"
                if ($r.Code -ne 0) {
                    $bad = @($parsed.Games | Where-Object { -not $_.Passed } | ForEach-Object { "$($_.Name) ($($_.Text))" })
                    $details += @($parsed.Games | Where-Object { -not $_.Passed } | ForEach-Object { "game log: artifacts/click-games/$($_.Name).log (in the checkout, ignored by git)" })
                    return @{ Passed = $false; Summary = "$($run.Label): click-games exit $($r.Code)$(if ($bad) { ': ' + ($bad -join '; ') })"; Details = $details; Data = (Read-ClickGamesOutput $all) }
                }
            }
            $data = Read-ClickGamesOutput $all
            @{ Passed = $true; Summary = "$(@($data.Games).Count) games"; Details = $details; Data = $data }
        } }
    @{ Name = 'visual-quick'; Title = 'tools/visual-check.ps1 -Quick (gallery audit and goldens at two sizes)'; Rerun = (& $rerun 'visual-quick'); Run = {
            $r = Invoke-Logged (Get-Log 'visual-quick') $pwsh @('-NoProfile', '-File', (Join-Path $repo 'tools/visual-check.ps1'), '-Quick', '-NoBuild')
            $verdict = @($r.Lines | Where-Object { $_ -match '^visual check \(Quick\):' }) | Select-Object -First 1
            if ($r.Code -ne 0) { return @{ Passed = $false; Summary = "visual-check exit $($r.Code)$(if ($verdict) { ', ' + $verdict })"; Details = @($r.Lines | Where-Object { $_ -match '^\s+failed:' } | Select-Object -First 5) } }
            @{ Passed = $true; Summary = ''; Details = @($verdict) }
        } }
)

$results = Invoke-WeeklyAlphaGates -Gates $gates -Only $Gate -Always @('preflight')
if (-not $ctx.Decks) { $ctx.Decks = Get-PlayableDecks }

if ((Get-AllGatesPassed $results $Gate) -and $ctx.Version) {
    $notesPath = Join-Path $OutDir "release-notes-$($ctx.Version.Tag).md"
    Set-Content -Path $notesPath -Value (Format-ReleaseNotes $ctx $results) -Encoding utf8
    $reh = if ($Rehearsal) { 'REHEARSAL: this checkout is not main, so these are for reading only. Do not publish from it.' }
    $ctx.Publish = Get-PublishPlan $ctx.Version $Summary $ctx.ClientCommitFull (Get-DisplayPath $notesPath) $reh
}
$report = Format-WeeklyAlphaReport $ctx $results $Gate
$reportPath = Join-Path $OutDir 'report.md'
Set-Content -Path $reportPath -Value $report -Encoding utf8

Write-Host ''
Write-Host $report
Write-Host "Report and logs: $OutDir"
$failed = @($results | Where-Object Status -eq 'FAIL')
if ($failed.Count -gt 0) {
    $f = $failed[0]
    Write-Host "FAILED at gate '$($f.Name)': $($f.Summary)" -ForegroundColor Red
    Write-Host "Re-run it: $($f.Rerun)" -ForegroundColor Red
    exit 1
}
exit 0
