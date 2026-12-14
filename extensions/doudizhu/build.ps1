[CmdletBinding()]
param([string]$Configuration = 'Debug', [string]$Destination, [switch]$Test, [string]$Platform = 'all')
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
if (!$Destination) { $Destination = Join-Path $repo ".local/build/$Platform/doudizhu" }
$SdkPackages = Join-Path $repo 'node_modules/@roundtable/scene-kit/nuget'
$hash = (Get-FileHash (Join-Path $SdkPackages 'RoundTableMeeting.Scene.Sdk.0.1.0.nupkg')).Hash
$restore = Join-Path $repo ".local/restore/$hash"
if ($Test) {
    node --test (Join-Path $PSScriptRoot 'tests/hints.test.mjs')
    dotnet test (Join-Path $PSScriptRoot 'server/Doudizhu.Tests') -c $Configuration "-p:RestorePackagesPath=$restore" "-p:RestoreAdditionalProjectSources=$SdkPackages"
}
$runtimeArguments = @()
if ($Platform -ne 'all') {
    $runtimeArguments = @('--runtime', $Platform, '--self-contained', 'false')
}
dotnet publish (Join-Path $PSScriptRoot 'server/Doudizhu.Extension') -c $Configuration "-p:RestorePackagesPath=$restore" "-p:RestoreAdditionalProjectSources=$SdkPackages" -o (Join-Path $Destination 'server') @runtimeArguments
$ui = New-Item -ItemType Directory -Force (Join-Path $Destination 'client')
node (Join-Path $repo 'build-client.mjs') $PSScriptRoot (Join-Path $ui 'index.js')
Copy-Item (Join-Path $PSScriptRoot 'extension.json') $Destination -Force
