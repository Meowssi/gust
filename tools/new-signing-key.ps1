# Makes one signing key for Gust releases. Run it twice: the everyday key and a spare.
# You type the passphrase; it is never stored or shown. Only the public key is printed.
#
#   .\tools\new-signing-key.ps1 "$HOME\gust-keys\everyday.key"
#   .\tools\new-signing-key.ps1 "$HOME\gust-keys\spare.key"
param([Parameter(Mandatory)][string]$Path)

$full = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path)
dotnet run --project (Join-Path $PSScriptRoot 'Gust.Release') -c Release -- new-key $full
exit $LASTEXITCODE
