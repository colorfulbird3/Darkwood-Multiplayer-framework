# Run from a Git checkout. This builds locally and never installs plugins.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $TelepathyPath,
    [ValidateRange(1,100)][int] $Rounds = 10,
    [switch] $WithGame
)
$ErrorActionPreference = 'Stop'
$previous = $env:DMF_TELEPATHY_PATH
$resolved = (Resolve-Path -LiteralPath $TelepathyPath).Path
if (-not (Test-Path -LiteralPath $resolved -PathType Leaf)) { throw 'Expected a trusted Telepathy.dll file.' }

function Invoke-DmfCheck([string[]] $Arguments) {
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet $Arguments failed ($LASTEXITCODE)" }
}

Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    $env:DMF_TELEPATHY_PATH = $resolved
    Invoke-DmfCheck @('test', 'tests/DarkwoodMultiplayerFramework.UnitTests', '-c', 'Release')
    Invoke-DmfCheck @('run', '--project', 'src/DarkwoodMultiplayerFramework.SelfTests', '-c', 'Release')
    Invoke-DmfCheck @('run', '--project', 'examples/TransportProbe', '-f', 'net7.0', '-c', 'Release', '--', "$Rounds")
    if ($WithGame) {
        Invoke-DmfCheck @('build', 'src/DarkwoodMultiplayerFramework.DarkwoodAdapter', '-c', 'Release')
        Invoke-DmfCheck @('build', 'examples/TransportProbe', '-c', 'Release', '-f', 'net472')
    }
}
finally {
    $env:DMF_TELEPATHY_PATH = $previous
    Pop-Location
}
