<#
.SYNOPSIS
  Summarizes a failed whole-game sweep run in GitHub Actions.
.DESCRIPTION
  Reads TRX files under -Results and appends the failure counts to the run summary.
  -DryRun prints the summary without modifying the summary file.
#>
param(
    [Parameter(Mandatory)] [string] $Results,
    [string] $RunUrl = '',
    [string] $EngineSha = '',
    [switch] $DryRun
)
$ErrorActionPreference = 'Stop'
$shown = 20

$files = @(if (Test-Path -LiteralPath $Results) { Get-ChildItem -LiteralPath $Results -Recurse -File -Filter *.trx })
$unreadable = 0
$failed = @(foreach ($file in $files) {
    try {
        $trx = [xml](Get-Content -LiteralPath $file.FullName -Raw)
        if ($trx.DocumentElement.LocalName -ne 'TestRun') { throw 'Expected a TRX test run.' }
        $methods = @{}
        foreach ($definition in $trx.TestRun.TestDefinitions.UnitTest) {
            $id = [guid]::Empty
            if (-not [guid]::TryParseExact($definition.GetAttribute('id'), 'D', [ref]$id)) { continue }
            $method = $definition.TestMethod
            if ($methods.ContainsKey($id) -or $method -isnot [Xml.XmlElement]) {
                $methods[$id] = 'Unidentified test'
                continue
            }
            $className = $method.GetAttribute('className')
            $methodName = $method.GetAttribute('name')
            $name = "$className.$methodName"
            $validClass = $className -cmatch '\A[A-Za-z_][A-Za-z0-9_]*(?:[.+][A-Za-z_][A-Za-z0-9_]*)*\z'
            $validMethod = $methodName -cmatch '\A[A-Za-z_][A-Za-z0-9_]*\z'
            if ($name.Length -le 220 -and $validClass -and $validMethod) {
                $methods[$id] = $name
            } else {
                $methods[$id] = 'Unidentified test'
            }
        }
        foreach ($case in $trx.TestRun.Results.UnitTestResult | Where-Object outcome -eq 'Failed') {
            $id = [guid]::Empty
            if ([guid]::TryParseExact($case.GetAttribute('testId'), 'D', [ref]$id) -and $methods.ContainsKey($id)) {
                $methods[$id]
            } else {
                'Unidentified test'
            }
        }
    } catch {
        $unreadable++
    }
})

$body = @('## Whole-game sweep failures', '', "Engine revision: ``$EngineSha``.", '')
if ($RunUrl) { $body += "[Actions run and TRX artifact]($RunUrl)", '' }
if ($unreadable) { $body += "$unreadable result file(s) could not be read.", '' }
if ($failed.Count -eq 0) {
    $body += 'No failed test was recorded. See the run log for restore, build, timeout, or test host errors.'
} else {
    $body += "$($failed.Count) failing test case(s). Counts for the first $shown test names:", '```'
    $body += $failed | Group-Object | Sort-Object Name |
        Select-Object -First $shown | ForEach-Object { "$($_.Count)  $($_.Name)" }
    $body += '```'
}
$body += '', 'Track follow-up in the [Majik Project](https://github.com/users/bg9m9r/projects/4).'
$text = $body -join "`n"

if ($DryRun -or -not $env:GITHUB_STEP_SUMMARY) {
    $text
} else {
    Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Value $text -Encoding utf8
}
