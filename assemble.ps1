#requires -Version 7.3
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Site,
    [Parameter(Mandatory)][string]$SiteSha256,
    [Parameter(Mandatory)][string]$Market,
    [Parameter(Mandatory)][string]$IndexSha256,
    [Parameter(Mandatory)][string]$Fingerprint,
    [Parameter(Mandatory)][ValidateSet('win-x64','linux-x64')][string]$Platform,
    [Parameter(Mandatory)][string]$Output
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$tool = Join-Path $PSScriptRoot 'node_modules/@roundtable/scene-kit/market/MarketPack.dll'
$Output = [IO.Path]::GetFullPath($Output, $PWD.Path)
if (Test-Path -LiteralPath $Output) { throw '输出必须是全新目录。' }
$parent = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Output))
$work = $parent.CreateSubdirectory('.assemble-' + [guid]::NewGuid())
function Copy-Verified([string]$Path, [string]$Dest, [string]$Digest) {
    Copy-Item -LiteralPath $Path -Destination $Dest
    if ((Get-FileHash -LiteralPath $Dest).Hash -ne $Digest) { throw "摘要不匹配 $Path" }
}
try {
    $siteZip = Join-Path $work.FullName 'site.zip'
    Copy-Verified $Site $siteZip $SiteSha256
    $siteRoot = Join-Path $work.FullName 'RoundTableMeeting'
    [IO.Compression.ZipFile]::ExtractToDirectory($siteZip, $work.FullName)
    $deps = Get-Content -Raw -LiteralPath (Join-Path $siteRoot 'RoundTableMeeting.deps.json') | ConvertFrom-Json -AsHashtable
    if (!$deps.runtimeTarget.name.EndsWith("/$Platform")) { throw '站点平台不匹配。' }
    $extensions = Join-Path $siteRoot 'extensions'
    if ((Get-ChildItem -LiteralPath $extensions -Force).Count -ne 1 -or
        !(Test-Path -LiteralPath (Join-Path $extensions 'meeting/extension.json')) -or
        (Test-Path -LiteralPath (Join-Path $siteRoot 'market'))) { throw '需要只含默认会议的站点成品。' }

    $stage = $work.CreateSubdirectory('verify').FullName
    $index = Join-Path $stage 'roundtable-market.json'
    Copy-Verified (Join-Path $Market 'roundtable-market.json') $index $IndexSha256
    $snapshot = Get-Content -LiteralPath $index -Raw | ConvertFrom-Json -AsHashtable
    $ids = @('gomoku','xiangqi','soup','doudizhu')
    if ($snapshot.plugins.Count -ne $ids.Count) { throw '需要完整四款游戏快照。' }
    foreach ($id in $ids) {
        $games = @($snapshot.plugins | Where-Object id -CEQ $id)
        $game = $games[0]
        if ($games.Count -ne 1 -or !$deps.libraries.Contains("RoundTableMeeting.Scene.Sdk/$($game.sdkVersion)")) {
            throw "缺少游戏或 SDK 版本不匹配 $id"
        }
        $packages = @($game.packages | Where-Object platform -CEQ $Platform)
        $package = $packages[0]
        if ($packages.Count -ne 1 -or $game.version -cnotmatch '^\d+\.\d+\.\d+$' -or
            $game.release -cne "$id-v$($game.version)" -or $package.asset -cne "$id-$($game.version)-$Platform.zip") {
            throw "发行版本或平台不匹配 $id"
        }
        $key = [Convert]::FromBase64String($package.publicKey)
        if ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($key)) -ne $Fingerprint) {
            throw "发布者指纹不匹配 $id"
        }
        Copy-Verified (Join-Path $Market $package.asset) (Join-Path $stage $package.asset) $package.sha256
        # 013 signs each platform separately. Keep the signed fields unchanged.
        $game.packages = $packages
    }
    $snapshot | ConvertTo-Json -Depth 100 | Set-Content -LiteralPath $index -Encoding utf8NoBOM
    foreach ($game in $snapshot.plugins) {
        dotnet $tool verify $stage $game.id
        $folder = Join-Path $extensions $game.id
        [IO.Compression.ZipFile]::ExtractToDirectory((Join-Path $stage $game.packages[0].asset), $folder)
        $manifest = Get-Content -Raw -LiteralPath (Join-Path $folder 'extension.json') | ConvertFrom-Json
        $component = [IO.Path]::ChangeExtension($manifest.server.entry, 'deps.json')
        $runtime = Get-Content -Raw -LiteralPath (Join-Path $folder $component) | ConvertFrom-Json -AsHashtable
        if ($runtime.runtimeTarget.name -cne $deps.runtimeTarget.name -or
            !$runtime.libraries.Contains("RoundTableMeeting.Scene.Sdk/$($game.sdkVersion)")) {
            throw "插件实际运行平台或 SDK 不匹配 $($game.id)"
        }
    }
    [IO.Directory]::Move($siteRoot, $Output)
} finally {
    $work.Delete($true)
}
