$ErrorActionPreference = 'Stop'
$report = Join-Path $PSScriptRoot 'report-sweeps.ps1'
$temp = [IO.Directory]::CreateTempSubdirectory('majik-sweep-report-').FullName
$priorSummary = $env:GITHUB_STEP_SUMMARY
try {
    $env:GITHUB_STEP_SUMMARY = Join-Path $temp 'summary.md'
    'Earlier step' | Set-Content -LiteralPath $env:GITHUB_STEP_SUMMARY

    $missing = & $report -Results (Join-Path $temp 'missing') -DryRun
    if ($missing -notmatch 'No failed test was recorded') { throw 'Missing results must explain the failure.' }
    if ((Get-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Raw).Trim() -ne 'Earlier step') {
        throw 'Dry run must leave the summary file untouched.'
    }

    @'
<TestRun><TestDefinitions>
  <UnitTest id="00000000-0000-0000-0000-000000000001">
    <TestMethod className="Sweeps" name="CanFinish" />
  </UnitTest>
  <UnitTest id="00000000-0000-0000-0000-000000000002">
    <TestMethod className="C:\Users\example\fake" name="BadName" />
  </UnitTest>
</TestDefinitions><Results>
  <UnitTestResult outcome="Failed" testId="00000000-0000-0000-0000-000000000001" testName="Sweeps.CanFinish(&#10;private-parameter)">
    <Output><ErrorInfo><Message>private error</Message></ErrorInfo></Output>
  </UnitTestResult>
  <UnitTestResult outcome="Failed" testId="00000000-0000-0000-0000-000000000001" testName="C:\Users\example\display-name" />
  <UnitTestResult outcome="Failed" testId="00000000-0000-0000-0000-000000000002" testName="Unknown()" />
  <UnitTestResult outcome="Passed" testName="Sweeps.Passed" />
</Results></TestRun>
'@ | Set-Content -LiteralPath (Join-Path $temp 'games.trx')
    '<invalid>' | Set-Content -LiteralPath (Join-Path $temp 'malformed.trx')
    '<not-trx />' | Set-Content -LiteralPath (Join-Path $temp 'unexpected.trx')
    & $report -Results $temp -EngineSha 'abc123' -RunUrl 'https://github.com/Majik-Gaming/majik.client/actions/runs/17'
    $summary = Get-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Raw
    foreach ($expected in @('Earlier step','abc123','runs/17','2 result file(s) could not be read','3 failing test case(s)','2  Sweeps.CanFinish','1  Unidentified test')) {
        if (-not $summary.Contains($expected)) { throw "Missing summary text: $expected" }
    }
    foreach ($hidden in @('private-parameter','C:\Users','display-name','private error','Sweeps.Passed', $temp)) {
        if ($summary.Contains($hidden)) { throw 'Summary exposed private details or passing tests.' }
    }
    Write-Output 'Whole-game sweep summary checks passed.'
} finally {
    $env:GITHUB_STEP_SUMMARY = $priorSummary
    [IO.Directory]::Delete($temp, $true)
}
