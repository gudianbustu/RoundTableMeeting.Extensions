#requires -Version 7.3
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Id,
    [string]$Key,
    [string[]]$Platform = @('win-x64', 'linux-x64'),
    [string]$Output = (Join-Path $PSScriptRoot '../../.local/market-release'),
    [string]$Description = ''
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
if ($Id -cnotmatch '\A[a-z][a-z0-9-]*\z' -or $Id -match '\A(con|prn|aux|nul|com[1-9]|lpt[1-9])\z') {
    throw '请输入有效的扩展 ID。'
}
if (!$Platform.Count -or @($Platform -cnotmatch '\A[a-z0-9]+(-[a-z0-9]+)+\z').Count) {
    throw '请提供具体的运行平台，例如 win-x64 或 linux-x64。'
}
if ($env:GITHUB_ACTIONS -eq 'true') { throw 'GitHub Actions 仅用于校验已签名的产物。' }
if (!$Key -or !(Test-Path -LiteralPath $Key -PathType Leaf)) { throw '请通过 -Key 指定作者本地的签名私钥文件。' }
$Key = [IO.Path]::GetFullPath($Key, $PWD.Path)
$Output = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($Output, $PWD.Path))
if ($Output -eq $repo) { throw '请使用独立输出目录，以便审阅市场目录变更。' }
$index = Join-Path $repo 'roundtable-market.json'
$candidate = Join-Path $Output 'roundtable-market.json'
# A fresh candidate always starts from the reviewed root, never an older staging directory.
if (Test-Path -LiteralPath $candidate) { throw '请使用新的候选目录。' }
[IO.Directory]::CreateDirectory($Output) | Out-Null
if (Test-Path -LiteralPath $index) { [IO.File]::Copy($index, $candidate) }
$tool = Join-Path $repo 'node_modules/@roundtable/scene-kit/market/MarketPack.dll'

$ids = if ($Id -ceq 'all') { @('gomoku','xiangqi','soup','doudizhu') } else { @($Id) }
foreach ($Id in $ids) {
    if ($Id -cnotin @('gomoku','xiangqi','soup','doudizhu')) { throw '未知的游戏 ID。' }
    $source = Join-Path $repo "extensions/$Id"
    $build = Join-Path $source 'build.ps1'
    $manifest = Get-Content -LiteralPath (Join-Path $source 'extension.json') -Raw | ConvertFrom-Json
    if ($manifest.id -cne $Id -or !(Test-Path -LiteralPath $build -PathType Leaf)) {
        throw '扩展目录与清单不匹配或缺少构建脚本。'
    }
    if (!(Get-Command -Name $build).Parameters.ContainsKey('Platform')) {
        throw '该扩展的构建脚本尚未声明 Platform 参数，不能发布指定平台的成品。'
    }

    # 只从新建的构建目录打包，避免把运行中的扩展数据库或旧依赖带入发布物。
    $work = [IO.Directory]::CreateTempSubdirectory('roundtable-official-')
    try {
        foreach ($rid in $Platform) {
            $destination = Join-Path $work.FullName $rid
            & $build -Configuration Release -Destination $destination -Platform $rid
            $built = Get-Content -LiteralPath (Join-Path $destination 'extension.json') -Raw | ConvertFrom-Json
            if ($built.id -cne $Id -or $built.version -cne $manifest.version) {
                throw '插件构建产物与源码声明的 ID 或版本不一致。'
            }
            $name = if (Test-Path -LiteralPath $candidate) { '' } else { '圆桌游戏' }
            dotnet $tool pack $destination $Output $rid $name $Description '' $Key
        }
        dotnet $tool verify $Output $Id
    }
    finally {
        if ($work.Parent.FullName -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and
            $work.Name.StartsWith('roundtable-official-')) {
            Remove-Item -LiteralPath $work.FullName -Recurse -Force
        }
    }
}
