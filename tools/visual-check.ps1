<#
.SYNOPSIS
  Render the client and check it by machine (periodic validation, not part of the inner loop).
.DESCRIPTION
  Tiers:
    -Quick (default)  layout audit over the gallery + golden-image compare at 1920x1080 (the design
                      size) and 1280x720 (the tightest), #39.
                      Run after a UI change. Target: under three minutes without the build.
    -Full             everything: build + Ui/Presentation tests, gallery golden + audit at all four
                      sizes (1280x720, 1440x900, 1920x1080, 2560x1440), via-UI
                      playthroughs (3 deck pairs x seeds 1-2, mouse and keyboard) with the audit at
                      every prompt, the UI scenario tests, then the review pack. Run before a
                      milestone or after a larger feature.
    -Gallery          the gallery golden + audit only, at all four sizes or those of -Size: what CI's
                      gallery-goldens job runs, and how to refresh every baseline (-UpdateGolden).
  Subsets: -Scenes <filter> (gallery scenes whose name contains it), -Tests <filter> (scenario
  tests, a dotnet test --filter expression). -UpdateGolden rewrites tests/golden/ from this run
  (never touched otherwise). -ChangedOnly packages only frames whose golden changed or that have
  audit findings.
  Output: artifacts/visual-check/ (gitignored): report.json, report.html, review/, golden/, audit/.
  Exit code 0 only when every hard check passed.
.EXAMPLE
  tools/visual-check.ps1                       # Quick
  tools/visual-check.ps1 -Scenes 33            # Quick, the mode/choice list scenes only
  tools/visual-check.ps1 -Full -ChangedOnly
  tools/visual-check.ps1 -UpdateGolden         # accept the current look as the new baselines
  tools/visual-check.ps1 -Gallery -Size 1440x900  # one size's gallery against its baselines
#>
param(
    [switch]$Quick,
    [switch]$Full,
    [switch]$Gallery,
    [ValidateSet('1280x720', '1440x900', '1920x1080', '2560x1440')]
    [string[]]$Size,
    [string]$Scenes,
    [string]$Tests,
    [switch]$UpdateGolden,
    [switch]$ChangedOnly,
    [switch]$NoBuild,
    [switch]$DesignReview,
    [switch]$Motion,
    # Show the Godot windows on this desktop (debugging the tool itself). Default: every rendering
    # run is on its own hidden desktop: no window, no focus, no taskbar entry (VisualCheck hidden).
    [switch]$Visible
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$godot = Join-Path $PSScriptRoot 'godot\Godot_v4.7.2-stable_mono_win64\Godot_v4.7.2-stable_mono_win64_console.exe'
if (-not (Test-Path $godot)) { throw "Godot not found; run tools/get-godot.ps1 first." }
if ($Gallery -and ($Full -or $Quick)) { throw '-Gallery is a tier of its own: leave out -Full and -Quick.' }
if ($Size -and -not $Gallery) { throw '-Size goes with -Gallery.' }
$tier = if ($Gallery) { 'Gallery' } elseif ($Full) { 'Full' } else { 'Quick' }

# Automated runs never show a window or take focus: Godot runs on a hidden desktop. The launcher
# warns (in the run's log) if the visible desktop's foreground window changes meanwhile.
# Every run's shutdown is checked here (#200): the client holds its finalizer thread at quit, so a
# Godot resource left for a finalizer is always named by the engine ("Leaked unsafe reference").
# Such a run exits 97. A run that finished its work and then died says so.
$shutdownProblems = [System.Collections.Generic.List[string]]::new()
function Invoke-Godot {
    # Callers quote '--' (the user-argument separator): a bare -- is eaten by PowerShell when it calls a function.
    $run = @{ leaks = 0; done = $false }
    $watch = {
        $line = "$_"
        if ($line -match 'Leaked unsafe reference') { $run.leaks++ }
        if ($line -match '^\[(gallery|autoplay)\].*done: exit 0') { $run.done = $true }
        $line
    }
    if ($Visible) { & $godot @args 2>&1 | ForEach-Object $watch }
    else {
        $launcher = Join-Path $repo 'tools\VisualCheck\bin\Debug\net10.0\Majik.Client.VisualCheck.exe'
        if (-not (Test-Path $launcher)) { dotnet build (Join-Path $repo 'tools\VisualCheck') -v q -nologo | Out-Null }
        & $launcher hidden -- $godot --audio-driver Dummy @args 2>&1 | ForEach-Object $watch # no sound either
    }
    $what = ($args | Where-Object { "$_" -match '^--(gallery|autoplay|resolution=|seed=|deck=)' }) -join ' '
    $global:LASTEXITCODE = Resolve-Shutdown $what $run.leaks $run.done $LASTEXITCODE
}
# The verdict on a finished run's shutdown: its exit code, or 97 when only a leftover resource spoilt it.
function Resolve-Shutdown([string]$what, [int]$leaks, [bool]$done, [int]$code) {
    if ($done -and $code -ne 0) {
        $shutdownProblems.Add("shutdown ($what): the run finished its work (done: exit 0) and then died with exit $code")
    }
    if ($leaks -gt 0) {
        $shutdownProblems.Add("shutdown ($what): $leaks Godot resource(s) left for a finalizer ('Leaked unsafe reference' in the log)")
        if ($code -eq 0) { return 97 }
    }
    $code
}
$art = Join-Path $repo 'artifacts\visual-check'
$golden = Join-Path $repo 'tests\golden'
$game = Join-Path $repo 'game'
$tool = Join-Path $repo 'tools\VisualCheck\bin\Debug\net10.0\Majik.Client.VisualCheck.exe'
# Clear only what this tier writes (a keep-by-default list): anything else here (aa/ crops,
# fidelity side-by-sides, design-review captures, motion, another tier's runs) stays.
# Contents only: the folder may be open elsewhere. -DesignReview and -Motion clear their own folders.
if ((Test-Path $art) -and -not $DesignReview) {
    $ours = @('golden', 'golden.log', 'gallery-*.log', 'audit\gallery-*', 'review', 'report.json', 'report.html', 'timings.json')
    if ($tier -eq 'Full') { $ours += @('via-ui-*.log', 'audit\via-ui-*', 'ui-scenarios', 'ui-scenarios.log', 'ui-scenarios.trx') }
    foreach ($pattern in $ours) {
        Get-ChildItem (Join-Path $art $pattern) -Force -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force
    }
}
New-Item -ItemType Directory -Force $art | Out-Null
$timings = [ordered]@{}

# Every run reports its own exit code here and nowhere else (#247): any non-zero code is a failure.
# Codes are never compared or combined by size: a Windows crash code is negative (an access
# violation reads as -1073741819), so the largest of 0 and a crash is 0.
$runFailures = [System.Collections.Generic.List[string]]::new()
function Add-Run([string]$run, [int]$code) {
    Write-Host "   $run exit $code"
    if ($code -ne 0) { $runFailures.Add("$run exit $code") }
}

# ── Design review (online, real images): the gallery plus two via-UI playthroughs at both sizes ──
if ($DesignReview) {
    $dr = Join-Path $art 'design-review'
    if (Test-Path $dr) { Get-ChildItem $dr -Force | Remove-Item -Recurse -Force }
    New-Item -ItemType Directory -Force $dr | Out-Null
    $start = Get-Date
    if (-not $NoBuild) {
        dotnet build (Join-Path $repo 'Majik.Client.sln') --source https://api.nuget.org/v3/index.json -v q -nologo | Out-Null
        Add-Run 'build' $LASTEXITCODE
        if ($runFailures.Count -gt 0) { Write-Host 'build failed' -ForegroundColor Red; exit 1 }
    }
    $plays = @(@('Yawg', 'Burn', 1), @('Burn', 'Yawg', 2))
    foreach ($size in '1920x1080', '1280x720') {
        $only = if ($Scenes) { @("--only=$Scenes") } else { @() }
        Invoke-Godot --path $game '--' @(@('--gallery', '--online', "--resolution=$size", "--shots=$dr\$size\gallery", "--audit=$dr\audit\gallery-$size", "--audit-layer=gallery-$size") + $only) *> "$dr\gallery-$size.log"
        Add-Run "gallery $size" $LASTEXITCODE
        foreach ($p in $plays) {
            $run = "play-$($p[0])-vs-$($p[1])-s$($p[2])".ToLower()
            Invoke-Godot --path $game '--' '--autoplay' '--via-ui=mouse' '--online' '--await-images' "--resolution=$size" "--seed=$($p[2])" `
                "--deck=$($p[0])" "--bot=$($p[1])" "--live=$dr\$size\$run" '--turns=12' '--timeout-s=120' "--audit=$dr\audit\$run-$size" "--audit-layer=$run-$size" *> "$dr\$run-$size.log"
            Add-Run "$run $size" $LASTEXITCODE
        }
    }
    & $tool design-review --dir $dr | Write-Host
    Add-Run 'contact sheets' $LASTEXITCODE
    $problems = @($runFailures) + @($shutdownProblems)
    foreach ($p in $problems) { Write-Host "  failed: $p" -ForegroundColor Red }
    $verdict = if ($problems.Count -eq 0) { 'PASSED' } else { 'FAILED' }
    Write-Host ("design review: {0}, {1:n0} s; folder {2}" -f $verdict, ((Get-Date) - $start).TotalSeconds, $dr)
    exit ([int]($problems.Count -gt 0))
}
$failed = [System.Collections.Generic.List[string]]::new()

# A step's body calls Add-Run once for every run it makes; the step fails if any of them failed.
function Step([string]$name, [scriptblock]$body) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    Write-Host "== $name" -ForegroundColor Cyan
    $runFailures.Clear()
    & $body
    $timings[$name] = [math]::Round($sw.Elapsed.TotalSeconds, 1)
    if ($runFailures.Count -gt 0) { $failed.Add("$name ($($runFailures -join ', '))") }
    Write-Host "   ${name}: $($timings[$name]) s, $(if ($runFailures.Count -gt 0) { 'FAILED' } else { 'ok' })"
}

function Godot([string]$run, [string[]]$gameArgs, [string]$log) {
    Invoke-Godot --path $game '--' @gameArgs *> $log
    Add-Run $run $LASTEXITCODE
}

if (-not $NoBuild) {
    Step 'build' {
        dotnet build (Join-Path $repo 'Majik.Client.sln') --source https://api.nuget.org/v3/index.json -v q -nologo | Out-Null
        Add-Run 'build' $LASTEXITCODE
    }
    if ($failed.Count -gt 0) { Write-Host 'build failed' -ForegroundColor Red; exit 1 }
}

if ($tier -eq 'Full') {
    Step 'board update counts' {
        foreach ($mode in @('on', 'off')) {
            Invoke-Godot --fixed-fps 60 --path $game '--' "--cue-benchmark=$mode" --board-update-check --resolution=1920x1080 *> "$art/board-update-$mode.log"
            Add-Run "board update counts ($mode)" $LASTEXITCODE
        }
    }
    Step 'ui+presentation tests' {
        dotnet test (Join-Path $repo 'tests\Majik.Client.Ui.Tests') --no-build -nologo -v q | Out-Null
        Add-Run 'Majik.Client.Ui.Tests' $LASTEXITCODE
        dotnet test (Join-Path $repo 'tests\Majik.Client.Presentation.Tests') --no-build -nologo -v q | Out-Null
        Add-Run 'Majik.Client.Presentation.Tests' $LASTEXITCODE
    }
}

# ── Layers 1 + 3: the gallery, golden mode, audited: Quick at 1920x1080 and 1280x720, Full at all four (#39) ──
$only = if ($Scenes) { @("--only=$Scenes") } else { @() }
$sizes = if ($Size) { $Size } elseif ($tier -ne 'Quick') { @('1280x720', '1440x900', '1920x1080', '2560x1440') } else { @('1920x1080', '1280x720') }
# The gallery is most of the check (#250), so:
#  - every frame is a fixed 1/60 s of game time, drawn with no vsync: a scene settles for the same
#    game time on any machine, in as little wall time as the machine can draw it;
#  - two sizes run at once, each on its own hidden desktop (one at a time with -Visible).
$clock = @('--fixed-fps', '60', '--disable-vsync')
function Get-GalleryArgs([string]$size) {
    @('--gallery', '--golden', '--offline', "--resolution=$size",
        "--shots=$art\golden\actual\$size", "--audit=$art\audit\gallery-$size", "--audit-layer=gallery-$size") + $only
}
function Invoke-Galleries([string[]]$batch) {
    if (-not (Test-Path $tool)) { dotnet build (Join-Path $repo 'tools\VisualCheck') -v q -nologo | Out-Null }
    $jobs = @(foreach ($size in $batch) {
        $argv = @('hidden', '--desktop', "majik-gallery-$size", '--', $godot, '--audio-driver', 'Dummy') + $clock +
            @('--path', $game, '--') + (Get-GalleryArgs $size)
        # Each run has its own user:// (Godot finds it under APPDATA). The two are the same scenes on
        # the same fixed clock, so they write files of the same name, and a refused write shows on
        # screen (the "Saved for a bug report" line of an unanswerable prompt).
        Start-Job -Name $size -ArgumentList $tool, $argv, "$art\gallery-$size.log", "$art\userdata\$size" -ScriptBlock {
            param($launcher, $argv, $log, $userData)
            $env:APPDATA = $userData
            New-Item -ItemType Directory -Force $userData | Out-Null
            $sw = [Diagnostics.Stopwatch]::StartNew()
            & $launcher @argv *> $log
            @{ Code = $LASTEXITCODE; Seconds = $sw.Elapsed.TotalSeconds }
        }
    })
    try {
        foreach ($job in $jobs) {
            $size = $job.Name
            # Continue: a job that could not start the launcher is reported as its run's failure below.
            $result = Receive-Job $job -Wait -ErrorAction Continue
            if ($null -eq $result.Code) { Add-Run "gallery $size (did not run)" -1; continue }
            $log = "$art\gallery-$size.log"
            $leaks = @(Select-String -LiteralPath $log -Pattern 'Leaked unsafe reference').Count
            $done = [bool](Select-String -LiteralPath $log -Pattern '^\[gallery\].*done: exit 0' -Quiet)
            Add-Run "gallery $size" (Resolve-Shutdown "--gallery --resolution=$size" $leaks $done $result.Code)
            $timings["gallery $size"] = [math]::Round($result.Seconds, 1)
        }
    }
    finally { $jobs | Remove-Job -Force }
}
Step 'galleries (golden + audit)' {
    if ($Visible) {
        foreach ($size in $sizes) {
            Invoke-Godot @clock --path $game '--' @(Get-GalleryArgs $size) *> "$art\gallery-$size.log"
            Add-Run "gallery $size" $LASTEXITCODE
        }
    }
    else {
        for ($i = 0; $i -lt $sizes.Count; $i += 2) { Invoke-Galleries ($sizes | Select-Object -Skip $i -First 2) }
    }
}
Step 'golden compare' {
    $g = @('golden', '--baseline', $golden, '--actual', "$art\golden\actual", '--out', "$art\golden")
    if ($UpdateGolden) { $g += '--update' }
    if ($Scenes) { $g += '--filtered' }
    & $tool @g | Tee-Object -FilePath "$art\golden.log" | Write-Host
    Add-Run 'golden compare' $LASTEXITCODE
}

# ── Layer 2: real games answered through the screen ──
if ($tier -eq 'Full') {
    $pairs = @(@('Yawg', 'Burn'), @('Burn', 'Yawg'), @('Yawg', 'Yawg'))
    foreach ($inp in 'mouse', 'keyboard') {
        Step "via-ui $inp" {
            foreach ($p in $pairs) {
                foreach ($seed in 1, 2) {
                    $run = "via-ui-$inp-$($p[0])-s$seed".ToLower()
                    Godot $run @('--autoplay', "--via-ui=$inp", "--seed=$seed", "--deck=$($p[0])", "--bot=$($p[1])", '--offline',
                        '--timeout-s=60', "--audit=$art\audit\$run", "--audit-layer=$run", '--audit-every') "$art\$run.log"
                }
            }
        }
    }
    # #39: one mouse playthrough at each of the other sizes (the runs above use the project's 1440x900).
    Step 'via-ui sizes' {
        foreach ($size in '1280x720', '1920x1080', '2560x1440') {
            $run = "via-ui-mouse-yawg-s1-$size"
            Godot $run @('--autoplay', '--via-ui=mouse', '--seed=1', '--deck=Yawg', '--bot=Burn', '--offline', "--resolution=$size",
                '--timeout-s=60', "--audit=$art\audit\$run", "--audit-layer=$run", '--audit-every') "$art\$run.log"
        }
    }
}

# ── Motion capture: Godot's movie writer over a short via-UI game (fixed frame rate, so tweens
#    are sampled at even steps) for a watchable .avi; then three whole via-UI games at a fixed
#    60 fps with --motion (MotionRecorder: a burst of frames after each transition starts), cut
#    into one labelled filmstrip per transition with measured durations and machine checks
#    (VisualCheck strips: motion/strips/, findings.txt). ──
if ($tier -eq 'Full' -or $Motion) {
    Step 'motion' {
        $mo = Join-Path $art 'motion'
        if (Test-Path $mo) { Get-ChildItem $mo -Force | Remove-Item -Recurse -Force }
        New-Item -ItemType Directory -Force (Join-Path $mo 'runs') | Out-Null
        $placeholders = "--image-dir=$mo\empty-image-cache"
        $game_ = @('--autoplay', '--via-ui=mouse', '--offline', $placeholders, '--seed=1', '--deck=Yawg', '--bot=Burn', "--live=$mo\stills", '--timeout-s=120')
        Invoke-Godot --path $game --write-movie "$mo\yawg-vs-burn-s1.avi" --fixed-fps 30 '--' @($game_ + '--turns=3') *> "$mo\movie.log"
        Add-Run 'movie' $LASTEXITCODE
        foreach ($run in @(@(1, 'Yawg', 'Burn'), @(2, 'Burn', 'Yawg'), @(3, 'Yawg', 'Yawg'))) {
            $d = Join-Path $mo "runs\$($run[1])-vs-$($run[2])-s$($run[0])"
            Invoke-Godot --path $game --fixed-fps 60 '--' --autoplay --via-ui=mouse --offline $placeholders "--seed=$($run[0])" "--deck=$($run[1])" "--bot=$($run[2])" `
                --resolution=1440x900 "--motion=$d" --timeout-s=400 *> "$d.log"
            Add-Run (Split-Path $d -Leaf) $LASTEXITCODE
        }
        & $tool design-review --dir "$mo\stills" | Write-Host
        Add-Run 'contact sheets' $LASTEXITCODE
        & $tool strips --dir $mo | Write-Host
        Add-Run 'strips' $LASTEXITCODE
    }
}

# ── Layer 5: UI scenario tests ──
$scenarioProject = Join-Path $repo 'tests\Majik.Client.UiScenarios'
if ($tier -eq 'Full' -or $Tests) {
    if (Test-Path $scenarioProject) {
        Step 'ui scenarios' {
            $f = if ($Tests) { $Tests } else { 'Category=UiScenario' }
            $env:MAJIK_SCENARIO_ARTIFACTS = Join-Path $repo 'artifacts\ui-scenarios'
            $env:MAJIK_UI_SCENARIOS = '1'
            $env:MAJIK_UPDATE_GOLDEN = if ($UpdateGolden) { '1' } else { '' }
            dotnet test $scenarioProject --no-build -nologo --filter $f --logger "trx;LogFileName=$art\ui-scenarios.trx" *> "$art\ui-scenarios.log"
            Add-Run 'Majik.Client.UiScenarios' $LASTEXITCODE
            & $tool scenarios --trx "$art\ui-scenarios.trx" --out "$art\ui-scenarios" | Write-Host
            Add-Run 'scenario results' $LASTEXITCODE
        }
    }
}

# ── Layer 4: the review pack and the merged report ──
$timings | ConvertTo-Json | Set-Content "$art\timings.json"
Step 'review pack' {
    $p = @('package', '--artifacts', $art, '--timings', "$art\timings.json")
    if ($ChangedOnly) { $p += '--changed-only' }
    & $tool @p | Write-Host
    Add-Run 'review pack' $LASTEXITCODE
}

# A shutdown problem fails the check on its own: a leftover resource does not change a crash's code.
$passed = $failed.Count -eq 0 -and $shutdownProblems.Count -eq 0
Write-Host ''
Write-Host "visual check ($tier): $(if ($passed) { 'PASSED' } else { 'FAILED' })" -ForegroundColor $(if ($passed) { 'Green' } else { 'Red' })
foreach ($f in $failed) { Write-Host "  failed: $f" -ForegroundColor Red }
foreach ($p in $shutdownProblems) { Write-Host "  failed: $p" -ForegroundColor Red }
# A warning, not a failure: the person's foreground window changed while a run was going (the
# runs are on a hidden desktop, so it was another program; the line names it).
$fg = Get-ChildItem $art -Recurse -Include *.log, *.txt -ErrorAction SilentlyContinue |
    Select-String -SimpleMatch '[hidden] WARNING: the foreground window changed' -ErrorAction SilentlyContinue
foreach ($w in $fg) { Write-Host "  warning: $($w.Filename): $($w.Line)" -ForegroundColor Yellow }
foreach ($k in $timings.Keys) { Write-Host ("  {0,-34} {1,7} s" -f $k, $timings[$k]) }
Write-Host "report: $art\report.html"
exit $(if ($passed) { 0 } else { 1 })
