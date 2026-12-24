<#
.SYNOPSIS
  The dotnet test filter of one shard of the UI scenario tests (ui-scenarios.yml).
.DESCRIPTION
  Lists the built tests and deals their methods out in turn, so every method is in exactly one of
  the -Of shards and a new one is picked up by itself. Prints the filter. Build the project first.
.EXAMPLE
  dotnet test tests/Majik.Client.UiScenarios --no-build --filter "$(tools/scenario-shard.ps1 -Shard 1 -Of 12)"
#>
param(
    [Parameter(Mandatory)][ValidateRange(1, 64)][int]$Shard,
    [Parameter(Mandatory)][ValidateRange(1, 64)][int]$Of
)
$ErrorActionPreference = 'Stop'
if ($Shard -gt $Of) { throw "Shard $Shard of $Of." }
$project = Join-Path (Split-Path $PSScriptRoot -Parent) 'tests/Majik.Client.UiScenarios'
$listed = dotnet test $project --no-build --list-tests
if ($LASTEXITCODE -ne 0) { throw "Listing the tests failed:`n$($listed -join "`n")" }
# A theory is listed once per case, with its arguments: the filter takes the method.
$methods = @($listed | ForEach-Object { if ($_ -match '^\s+(Majik\.Client\.UiScenarios\.[\w.]+)') { $Matches[1] } } | Sort-Object -Unique)
if ($methods.Count -lt $Of) { throw "Only $($methods.Count) tests listed for $Of shards." }
$mine = for ($i = $Shard - 1; $i -lt $methods.Count; $i += $Of) { "FullyQualifiedName=$($methods[$i])" }
$mine -join '|'
