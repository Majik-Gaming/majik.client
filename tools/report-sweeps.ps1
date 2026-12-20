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
        $trx.TestRun.Results.UnitTestResult | Where-Object outcome -eq 'Failed'
    } catch {
        $unreadable++
    }
})

# Everything from the tests goes in a code block, so nothing in it is read as Markdown or a mention.
function Format-Line([string] $text, [int] $max) {
    $line = ($text -replace '\s+', ' ' -replace '```', "'''").Trim()
    if ($line.Length -gt $max) { $line.Substring(0, $max) + '…' } else { $line }
}

$body = @('## Whole-game sweep failures', '', "Engine revision: ``$EngineSha``.", '')
if ($RunUrl) { $body += "[Actions run and TRX artifact]($RunUrl)", '' }
if ($unreadable) { $body += "$unreadable result file(s) could not be read.", '' }
if ($failed.Count -eq 0) {
    $body += 'No failed test was recorded. See the run log for restore, build, timeout, or test host errors.'
} else {
    $body += "$($failed.Count) failing test case(s). Counts for the first $shown test names:", '```'
    $body += $failed | Group-Object { $_.testName -replace '\(.*', '' } | Sort-Object Name |
        Select-Object -First $shown | ForEach-Object { "$($_.Count)  $(Format-Line $_.Name 220)" }
    $body += '```'
}
$body += '', 'Track follow-up in the [Majik Project](https://github.com/users/bg9m9r/projects/4).'
$text = $body -join "`n"

if ($DryRun -or -not $env:GITHUB_STEP_SUMMARY) {
    $text
} else {
    Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Value $text -Encoding utf8
}
