# Publishes a Gust release: both versions, built from master on GitHub and signed with your key.
# Raise the version in Directory.Build.props (by pull request) first. It shows every change since the last release and
# builds nothing until you confirm. -DryRun does everything except publish.
#
#   .\tools\make-release.ps1 -Key "$HOME\gust-keys\everyday.key" -Notes notes.txt
param(
    [Parameter(Mandatory)][string]$Key,
    [Parameter(Mandatory)][string]$Notes,
    [switch]$DryRun
)

$resolve = { param($p) $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($p) }
$arguments = @('release', '--key', (& $resolve $Key), '--notes', (& $resolve $Notes))
if ($DryRun) { $arguments += '--dry-run' }

Push-Location (Split-Path $PSScriptRoot)
try { dotnet run --project (Join-Path $PSScriptRoot 'Gust.Release') -c Release -- @arguments }
finally { Pop-Location }
exit $LASTEXITCODE
