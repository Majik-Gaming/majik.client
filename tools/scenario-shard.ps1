<#
.SYNOPSIS
  Deals the UI scenario tests out over the shards of ui-scenarios.yml, and checks the result.
.DESCRIPTION
  -Shard/-Of: lists the built tests and deals their methods by recorded duration
  (tools/scenario-durations.tsv): the longest first, each to the least loaded shard. A method with
  no record counts as slow, so a new scenario is not piled onto a full shard. Every method is in
  exactly one of the -Of shards, checked here. Prints the dotnet test filter; -ListedOut saves the
  listed test cases for -Verify. Build the project first.

  -Verify: every listed test case passed exactly once over the .trx files of all shards, under the
  folder given (which holds each shard's listed.txt too).

  -Record: rewrites the durations file from the .trx files under the folder given (the shards'
  result artifacts of one or more runs; several runs of a test are averaged).
.EXAMPLE
  dotnet test tests/Majik.Client.UiScenarios --no-build --filter "$(tools/scenario-shard.ps1 -Shard 1 -Of 8)"
.EXAMPLE
  gh run download <run id> -D results; tools/scenario-shard.ps1 -Record results
#>
[CmdletBinding(DefaultParameterSetName = 'Filter')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Filter')][ValidateRange(1, 64)][int]$Shard,
    [Parameter(Mandatory, ParameterSetName = 'Filter')][ValidateRange(1, 64)][int]$Of,
    [Parameter(ParameterSetName = 'Filter')][string]$ListedOut,
    # The test cases, one a line, in place of listing the built project (the script's own test).
    [Parameter(ParameterSetName = 'Filter')][string]$Listed,
    [Parameter(Mandatory, ParameterSetName = 'Verify')][string]$Verify,
    [Parameter(Mandatory, ParameterSetName = 'Record')][string]$Record,
    [string]$Durations = (Join-Path $PSScriptRoot 'scenario-durations.tsv')
)
$ErrorActionPreference = 'Stop'
$invariant = [Globalization.CultureInfo]::InvariantCulture

# A theory is listed once per case, with its arguments: a filter takes the method.
function Get-Method([string]$case) { ($case -split '\(', 2)[0] }

function Get-TrxResult([string]$folder) {
    foreach ($file in Get-ChildItem -LiteralPath $folder -Recurse -Filter *.trx) {
        $trx = [xml](Get-Content -LiteralPath $file.FullName -Raw)
        foreach ($r in $trx.TestRun.Results.UnitTestResult) {
            [pscustomobject]@{
                Name = [string]$r.testName
                Outcome = [string]$r.outcome
                Seconds = if ($r.duration) { [TimeSpan]::Parse($r.duration, $invariant).TotalSeconds } else { 0 }
            }
        }
    }
}

if ($PSCmdlet.ParameterSetName -eq 'Record') {
    $passed = @(Get-TrxResult $Record | Where-Object Outcome -eq 'Passed')
    if (-not $passed) { throw "No passed test in a .trx under $Record." }
    # Per run of a method, the sum of its cases; then the mean over the runs.
    $lines = $passed | Group-Object { Get-Method $_.Name } | Sort-Object Name -CaseSensitive | ForEach-Object {
        $cases = @($_.Group | Group-Object Name)
        $seconds = ($cases | ForEach-Object { ($_.Group | Measure-Object Seconds -Average).Average } | Measure-Object -Sum).Sum
        "{0}`t{1}" -f $_.Name, [Math]::Max(1, [Math]::Ceiling($seconds)).ToString($invariant)
    }
    Set-Content -LiteralPath $Durations -Value $lines
    "$($lines.Count) methods recorded in $Durations."
    return
}

if ($PSCmdlet.ParameterSetName -eq 'Verify') {
    $lists = @(Get-ChildItem -LiteralPath $Verify -Recurse -Filter listed.txt)
    if (-not $lists) { throw "No listed.txt under $Verify." }
    $expected = @(Get-Content -LiteralPath $lists[0].FullName | Sort-Object -CaseSensitive)
    foreach ($other in $lists) {
        if (((Get-Content -LiteralPath $other.FullName | Sort-Object -CaseSensitive) -join "`n") -cne ($expected -join "`n")) {
            throw 'The shards did not list the same tests.'
        }
    }
    $results = @(Get-TrxResult $Verify)
    $ran = @{}
    foreach ($r in $results) { $ran[$r.Name] += @($r.Outcome) }
    $problems = @(
        foreach ($case in $expected) {
            $outcomes = @($ran[$case] | Where-Object { $_ })
            if ($outcomes.Count -ne 1) { "ran $($outcomes.Count) times: $case" }
            elseif ($outcomes[0] -ne 'Passed') { "$($outcomes[0]): $case" }
        }
        foreach ($name in $ran.Keys) { if ($expected -cnotcontains $name) { "ran but not listed: $name" } }
    )
    if (-not $expected) { throw 'No test was listed.' }
    if ($problems) { throw "UI scenarios:`n$($problems -join "`n")" }
    "All $($expected.Count) UI scenarios passed, each in exactly one shard."
    return
}

if ($Shard -gt $Of) { throw "Shard $Shard of $Of." }
if ($Listed) {
    $cases = @(Get-Content -LiteralPath $Listed)
} else {
    $project = Join-Path (Split-Path $PSScriptRoot -Parent) 'tests/Majik.Client.UiScenarios'
    $output = dotnet test $project --no-build --list-tests
    if ($LASTEXITCODE -ne 0) { throw "Listing the tests failed:`n$($output -join "`n")" }
    $cases = @($output | ForEach-Object { if ($_ -match '^\s+(Majik\.Client\.UiScenarios\..+?)\s*$') { $Matches[1] } })
}
$methods = @($cases | ForEach-Object { Get-Method $_ } | Sort-Object -Unique -CaseSensitive)
if ($methods.Count -lt $Of) { throw "Only $($methods.Count) tests listed for $Of shards." }
if ($ListedOut) { Set-Content -LiteralPath $ListedOut -Value $cases }

$recorded = @{}
foreach ($line in Get-Content -LiteralPath $Durations) {
    $name, $seconds = $line -split "`t"
    $recorded[$name] = [double]::Parse($seconds, $invariant)
}
# No record: as slow as all but the slowest tenth, and never under a minute.
$sorted = @($recorded.Values | Sort-Object)
$unknown = [Math]::Max(60, $(if ($sorted) { $sorted[[int][Math]::Floor(0.9 * ($sorted.Count - 1))] } else { 0 }))

$load = [double[]]::new($Of)
$dealt = @(for ($i = 0; $i -lt $Of; $i++) { , [Collections.Generic.List[string]]::new() })
$weighted = $methods | ForEach-Object {
    [pscustomobject]@{ Name = $_; Seconds = if ($recorded.ContainsKey($_)) { $recorded[$_] } else { $unknown } }
} | Sort-Object @{ Expression = 'Seconds'; Descending = $true }, Name
foreach ($m in $weighted) {
    $least = 0
    for ($i = 1; $i -lt $Of; $i++) { if ($load[$i] -lt $load[$least]) { $least = $i } }
    $dealt[$least].Add($m.Name)
    $load[$least] += $m.Seconds
}

$all = @($dealt | ForEach-Object { $_ })
if ($all.Count -ne $methods.Count -or @($all | Sort-Object -Unique -CaseSensitive).Count -ne $methods.Count) {
    throw "The shards hold $($all.Count) of $($methods.Count) tests: not every test is in exactly one."
}
Write-Verbose ("planned seconds per shard: " + (($load | ForEach-Object { [int]$_ }) -join ', '))
($dealt[$Shard - 1] | ForEach-Object { "FullyQualifiedName=$_" }) -join '|'
