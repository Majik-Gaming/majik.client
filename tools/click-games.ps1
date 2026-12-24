<#
.SYNOPSIS
  Click-driven games (#94): full games where the human seat answers every prompt only by pressing
  the on-screen control (`--autoplay --clicks`), on a hidden desktop, and pass/fail per game.
.DESCRIPTION
  For every ordered pair of the given decks (so each deck in both seats) and seeds 1..N (with
  -Seats 3 or more: each deck against the table's mix of bot decks), plays one
  game with the scripted player picking its answer and the via-UI driver performing it by real
  input events. A prompt or choice no control does (or a board candidate with no node, #102) is
  exit 2 and the line naming it is printed. Runs go through `tools/VisualCheck hidden` (no window,
  no focus). Logs and per-game JSON reports: artifacts/click-games/.
  Before a build is offered for hand testing, these games pass for the decks under test (CLAUDE.md
  "Releasing").
.EXAMPLE
  tools/click-games.ps1                                   # Yawg vs Burn, both seats, seeds 1-5
  tools/click-games.ps1 -Decks Yawg,Burn,Prowess -Seeds 3 -Parallel 3
  tools/click-games.ps1 -Import tools/sample-decks/burn-moxfield.txt   # your seat plays the pasted list
  # your seat plays a saved deck of that folder, and so does the first of three bots:
  tools/click-games.ps1 -DecksDir <folder> -Saved 'My deck' -BotDecks 'My deck;TasigurValue;AureliaAggro' -Format commander -Seats 4 -Seeds 1 -TimeoutS 600
  tools/click-games.ps1 -Decks AureliaAggro,TasigurValue -Format commander -Seeds 1   # the Commander decks
  tools/click-games.ps1 -Decks AureliaAggro,TasigurValue -Format commander -Seats 4 -Seeds 1 -TimeoutS 600   # three bots
#>
param(
    [string[]]$Decks = @('Yawg', 'Burn'),
    [int]$Seeds = 5,
    [int]$FirstSeed = 1,
    # thorough: as active, and also uses each non-mana ability once per step (fetches, the Cauldron, loyalty).
    [ValidateSet('thorough', 'active', 'passive')][string]$Policy = 'thorough',
    [ValidateSet('mouse', 'keyboard')][string]$Via = 'mouse',
    [string]$Resolution = '1440x900',
    [int]$TimeoutS = 90,
    [int]$Parallel = 2,
    # A deck list file (#185): imported on deck select by clicks and typing, played against each of -Decks.
    [string]$Import,
    # The folder of saved decks the games read, never the player's own in an automated run.
    [string]$DecksDir,
    # A saved deck's name your seat plays (the whole name, commas and all), in place of -Decks.
    [string]$Saved,
    # The bot seats' decks, one a seat, split by ';' (Autoplay --bot), in place of the pairing or the mix.
    [string]$BotDecks,
    # The game's format id, chosen on deck select by clicks (#183, Autoplay --format): `commander` for the
    # Commander decks. Empty: the screen's own default (Modern).
    [string]$Format,
    # Players at the table, chosen by clicks (--seats; Commander offers 2 to 5). From 3 up each of -Decks
    # (or -Import) plays against the screen's mix of bot decks, attackers are divided among the opponents
    # (--spread-attacks) and the log gets a line per turn and attack (--table-log).
    [int]$Seats = 2,
    [switch]$NoBuild
)
$ErrorActionPreference = 'Stop'
# `pwsh -File ... -Decks Yawg,Burn` passes one string, not an array.
$Decks = @($Decks | ForEach-Object { $_ -split ',' } | Where-Object { $_ })
$repo = Split-Path $PSScriptRoot -Parent
$godot = Join-Path $PSScriptRoot 'godot\Godot_v4.7.2-stable_mono_win64\Godot_v4.7.2-stable_mono_win64_console.exe'
if (-not (Test-Path $godot)) { throw "Godot not found; run tools/get-godot.ps1 first." }
$launcher = Join-Path $repo 'tools\VisualCheck\bin\Debug\net10.0\Majik.Client.VisualCheck.exe'
if (-not $NoBuild) {
    dotnet build (Join-Path $repo 'Majik.Client.sln') --source https://api.nuget.org/v3/index.json -v q -nologo | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'build failed' }
    dotnet build (Join-Path $repo 'tools\VisualCheck') -v q -nologo | Out-Null
}
if (-not (Test-Path $launcher)) { throw "VisualCheck launcher not built: $launcher" }
$out = Join-Path $repo 'artifacts\click-games'
New-Item -ItemType Directory -Force $out | Out-Null

$list = if ($Import) { (Resolve-Path $Import).Path } else { $null }
$folder = if ($DecksDir) { (Resolve-Path $DecksDir).Path } else { $null }
$games = foreach ($a in $(if ($list) { @('imported') } elseif ($Saved) { @('saved') } else { $Decks })) {
    foreach ($b in $(if ($Seats -gt 2 -or $BotDecks) { @('mix') } else { $Decks })) {
        if ($a -eq $b -and $Decks.Count -gt 1) { continue }
        foreach ($s in $FirstSeed..($FirstSeed + $Seeds - 1)) { [pscustomobject]@{ Deck = $a; Bot = $b; Seed = $s } }
    }
}
Write-Host "click-driven games: $($games.Count) ($($Decks -join ', '); seeds $FirstSeed-$($FirstSeed + $Seeds - 1); policy $Policy; input $Via)"
$sw = [Diagnostics.Stopwatch]::StartNew()

$results = $games | ForEach-Object -ThrottleLimit $Parallel -Parallel {
    $g = $_
    $name = "$($g.Deck)-vs-$($g.Bot)-s$($g.Seed)".ToLower()
    $log = Join-Path $using:out "$name.log"
    $t = [Diagnostics.Stopwatch]::StartNew()
    $mine = if ($using:list) { "--import=$($using:list)" } elseif ($using:Saved) { "--deck=$($using:Saved)" } else { "--deck=$($g.Deck)" }
    $own = @(if ($using:folder) { "--decks-dir=$($using:folder)" })
    $fmt = @(if ($using:Format) { "--format=$($using:Format)" })
    $table = @(if ($using:Seats -gt 2) { "--seats=$($using:Seats)", '--spread-attacks', '--table-log' })
    if ($using:BotDecks) { $table += "--bot=$($using:BotDecks)" }
    elseif ($using:Seats -le 2) { $table += "--bot=$($g.Bot)" }
    & $using:launcher hidden -- $using:godot --audio-driver Dummy --path (Join-Path $using:repo 'game') -- `
        --autoplay "--clicks=$($using:Via)" "--policy=$($using:Policy)" --offline "--seed=$($g.Seed)" $mine @table @fmt @own `
        "--resolution=$($using:Resolution)" "--timeout-s=$($using:TimeoutS)" "--audit=$(Join-Path $using:out $name)" *> $log
    $code = $LASTEXITCODE
    $lines = Get-Content $log -ErrorAction SilentlyContinue
    $why = ($lines | Select-String -SimpleMatch '[autoplay] FAILED' | Select-Object -First 1).Line
    $over = ($lines | Select-String -SimpleMatch '[autoplay] game 1 over' | Select-Object -First 1).Line
    $driven = ($lines | Select-String -SimpleMatch '[autoplay] via-ui: exercised' | Select-Object -First 1).Line
    $auto = ($lines | Select-String -SimpleMatch '[autoplay] via-ui: answered by the client itself' | Select-Object -First 1).Line
    [pscustomobject]@{ Game = $name; Exit = $code; Seconds = [math]::Round($t.Elapsed.TotalSeconds); Result = $over; Why = $why; Driven = $driven; Auto = $auto; Log = $log }
}

$failed = 0
foreach ($r in $results | Sort-Object Game) {
    if ($r.Exit -eq 0) {
        Write-Host ("PASS {0} ({1} s): {2}" -f $r.Game, $r.Seconds, ($r.Result -replace '^\[autoplay\] ', '')) -ForegroundColor Green
        if ($r.Driven) { Write-Host "     $($r.Driven -replace '^\[autoplay\] via-ui: ', 'driven through the screen: ')" }
        if ($r.Auto) { Write-Host "     $($r.Auto -replace '^\[autoplay\] via-ui: ', '')" }
    }
    else {
        $failed++
        Write-Host ("FAIL {0} (exit {1}, {2} s): {3}" -f $r.Game, $r.Exit, $r.Seconds, ($r.Why ?? 'see log')) -ForegroundColor Red
        Write-Host "     log: $($r.Log)"
    }
}
Write-Host ("{0} of {1} games passed in {2:n0} s; output {3}" -f ($results.Count - $failed), $results.Count, $sw.Elapsed.TotalSeconds, $out)
exit ([int]($failed -gt 0))
