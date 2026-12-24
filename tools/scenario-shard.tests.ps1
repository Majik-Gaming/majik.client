$ErrorActionPreference = 'Stop'
$script = Join-Path $PSScriptRoot 'scenario-shard.ps1'
$temp = [IO.Directory]::CreateTempSubdirectory('majik-scenario-shard-').FullName
try {
    $p = 'Majik.Client.UiScenarios.A.'
    $listed = Join-Path $temp 'cases.txt'
    $durations = Join-Path $temp 'durations.tsv'
    $cases = @("${p}Long", "${p}Short1", "${p}Short2", "${p}New", "${p}Theory(n: 1)", "${p}Theory(n: 2)")
    Set-Content -LiteralPath $listed -Value $cases
    Set-Content -LiteralPath $durations -Value @("${p}Long`t200", "${p}Short1`t10", "${p}Short2`t10", "${p}Theory`t20", "${p}Gone`t5")

    $filters = 1..3 | ForEach-Object { & $script -Shard $_ -Of 3 -Listed $listed -Durations $durations }
    $dealt = @($filters | ForEach-Object { $_ -split '\|' })
    $expected = @('Long', 'Short1', 'Short2', 'New', 'Theory') | ForEach-Object { "FullyQualifiedName=$p$_" }
    if (($dealt | Sort-Object) -join ',' -cne (($expected | Sort-Object) -join ',')) { throw "Not every method in exactly one shard: $filters" }
    if ($filters[0] -ne "FullyQualifiedName=${p}Long") { throw "The longest must be alone: $($filters[0])" }
    # The unrecorded test counts as slow (as the 200 s one here), so it gets a shard to itself.
    if ($filters -notcontains "FullyQualifiedName=${p}New") { throw "An unknown test must count as slow: $filters" }
    $threw = $false
    try { & $script -Shard 1 -Of 9 -Listed $listed -Durations $durations } catch { $threw = $true }
    if (-not $threw) { throw 'More shards than tests must fail.' }

    function Write-Trx([string]$folder, [hashtable]$outcomes, [string[]]$list) {
        New-Item -ItemType Directory -Force $folder | Out-Null
        Set-Content -LiteralPath (Join-Path $folder 'listed.txt') -Value $list
        $rows = $outcomes.GetEnumerator() | ForEach-Object {
            "<UnitTestResult testName=`"$([Security.SecurityElement]::Escape($_.Key))`" outcome=`"$($_.Value)`" duration=`"00:00:12.5000000`" />"
        }
        Set-Content -LiteralPath (Join-Path $folder 'r.trx') -Value "<TestRun><Results>$($rows -join '')</Results></TestRun>"
    }
    function Test-Verify([string]$name, [hashtable]$one, [hashtable]$two, [string]$message) {
        $dir = Join-Path $temp $name
        Write-Trx (Join-Path $dir '1') $one @('a', 'b(n: "x")')
        Write-Trx (Join-Path $dir '2') $two @('a', 'b(n: "x")')
        $said = ''
        try { & $script -Verify $dir | Out-Null } catch { $said = "$_" }
        if ($message -eq '' -and $said) { throw "$name should pass: $said" }
        if ($message -ne '' -and -not $said.Contains($message)) { throw "$name should say '$message', said '$said'" }
    }
    Test-Verify 'good' @{ a = 'Passed' } @{ 'b(n: "x")' = 'Passed' } ''
    Test-Verify 'missing' @{ a = 'Passed' } @{} 'ran 0 times: b'
    Test-Verify 'twice' @{ a = 'Passed'; 'b(n: "x")' = 'Passed' } @{ a = 'Passed' } 'ran 2 times: a'
    Test-Verify 'skipped' @{ a = 'NotExecuted' } @{ 'b(n: "x")' = 'Passed' } 'NotExecuted: a'
    Test-Verify 'extra' @{ a = 'Passed'; c = 'Passed' } @{ 'b(n: "x")' = 'Passed' } 'not listed: c'

    $recorded = Join-Path $temp 'recorded.tsv'
    & $script -Record (Join-Path $temp 'good') -Durations $recorded | Out-Null
    if ((Get-Content -LiteralPath $recorded) -join ',' -cne "a`t13,b`t13") { throw "Recorded: $(Get-Content -LiteralPath $recorded)" }
    Write-Output 'Scenario shard checks passed.'
} finally {
    [IO.Directory]::Delete($temp, $true)
}
