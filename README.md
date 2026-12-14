# RoundTableMeeting.Extensions 游戏市场

一个 013 市场，四款独立发行的游戏。每个插件的版本来自对应的 extension.json。站点、默认会议、计数器、宿主插件和 SDK 在 RoundTableMeeting 维护。此目录不要求相邻主仓、已配置的远端或主仓 node_modules。

| ID | 设计与测试 | 类型 |
| --- | --- | --- |
| gomoku | [101 五子棋](docs/plans/101-五子棋/design.md) | 棋类 |
| xiangqi | [104 中国象棋](docs/plans/104-中国象棋/design.md) | 棋类 |
| soup | [103 海龟汤](docs/plans/103-海龟汤/design.md) | 推理 |
| doudizhu | [102 斗地主](docs/plans/102-斗地主/design.md) | 牌类 |

## 干净构建与验收

使用 Node.js 24.20.0、Corepack、PowerShell 7.3+、.NET 10 SDK。在根目录运行以下命令。首次还原需要 npm 和 NuGet 公共依赖。vendor 中的 scene-kit 0.1.0 由主仓 sdk/pack-scenes.mjs 生成，包含共享聊天、未读、侧栏、渲染插件、场景 SDK、MarketPack 和联验资源。升级时核对发布方提供的 SHA-512，换用新的版本归档并同步修改 package.json 与锁文件。不要编辑归档内容。

~~~powershell
corepack pnpm@11.24.0 install --frozen-lockfile --ignore-scripts
corepack pnpm@11.24.0 exec playwright install chromium
$games = 'gomoku','xiangqi','soup','doudizhu'
foreach ($id in $games) {
    & "./extensions/$id/build.ps1" -Test -Platform win-x64
}
node --test extensions/gomoku/tests/lifecycle.mjs sdk/market/build-official.test.mjs
~~~

每个 build.ps1 可单独运行，输出到 .local/build/<平台>/<ID>。省略平台时使用 all，仅用于开发。测试签名只在临时目录中生成。使用干净站点成品的副本进行本地联验，解压后把匹配平台的游戏成品目录复制到其 extensions 下，或使用下文离线组装的输出。不要传入正在运行的站点或真实数据。下列路径指向包含 RoundTableMeeting.dll 和 wwwroot 的目录。

~~~powershell
foreach ($id in $games) { node "./extensions/$id/tests/installed.mjs" .local/offline }
node extensions/gomoku/tests/room-chat.mjs .local/offline
~~~

## 作者本地签名与同仓发行

首次发行前不放占位目录。确定公开 GitHub 仓库、默认分支、受信任作者及源码版本后，首次用 014 工具 @roundtablemeeting/dev 的 roundtable-dev keygen 在工作区和 Git 仓库之外生成 P-256 密钥。妥善保管私钥，通过独立渠道公布公钥指纹，整个市场共用同一作者。示例中的变量由作者提供，$fingerprint 为独立核对的 64 位小写十六进制 SHA-256。严禁将私钥、测试目录或测试签名提交到仓库或传给 CI。

首次指定 all。单项升级时先同步默认分支，递增目标版本，把 $id 改为该游戏 ID，使用新的空输出目录。脚本以根目录完整快照为起点，按相同 ID 和版本合并 win-x64 与 linux-x64 附件。构建中断时丢弃候选目录重新构建。

~~~powershell
$id = 'all'
$base = if (Test-Path roundtable-market.json) { (Get-FileHash roundtable-market.json).Hash.ToLowerInvariant() } else { 'new' }
$out = '.local/candidate'
./sdk/market/build-official.ps1 -Id $id -Key $key -Output $out
$tool = 'node_modules/@roundtable/scene-kit/market/MarketPack.dll'
$changed = if ($id -eq 'all') { $games } else { @($id) }
foreach ($game in $changed) { dotnet $tool verify $out $game }
~~~

逐项审阅候选目录及附件。只在确定发布后，在该市场仓库的 GitHub Releases 中为每个变更游戏创建与 release 字段一致的标签（ID-v版本），指向对应源码提交，仅上传该条目列出的全部原始 ZIP。不要复用旧标签或替换已发布附件。确认同仓附件可下载后在本地运行以下命令，校验快照、版本、指纹、签名和附件，再写入唯一根目录文件。原目录发生变化或单项更新改写其他条目时会拒绝，重新同步并构建。审阅差异后按仓库协作流程将 roundtable-market.json 更新到默认分支。

~~~powershell
node sdk/market/accept.mjs $out $id $fingerprint $base
~~~

默认分支生效后，对各变更 ID 运行只读工作流「校验圆桌场景插件发行包」，或运行 dotnet $tool verify-github $ownerAndRepo $game，核验默认分支和同源 Releases。站点管理员添加此仓库并核对指纹，按实际运行平台批准版本及摘要。市场安装使用独立进程。

## 离线组装

只使用已审定的站点发布 ZIP（明确 win-x64 或 linux-x64）、完整市场快照和同仓 Releases 中该平台的四个签名附件。把目录文件和附件放在同一目录。独立取得并核对站点及目录 SHA-256、各游戏固定版本和可信作者指纹，禁止从待验证输入自行推导可信值。目录摘要锁定全部游戏版本和附件摘要。

~~~powershell
./assemble.ps1 -Site $zip -SiteSha256 $siteDigest -Market $snapshotDir -IndexSha256 $indexDigest -Fingerprint $fingerprint -Platform win-x64 -Output .local/offline
~~~

脚本核对站点依赖中的 RID 和 SDK，按平台验证包签名、摘要、清单及入口，只输出新目录。预置游戏按本地扩展在站点进程内加载，与同 ID 市场安装互斥。全平台站点请在部署后通过市场安装。此流程不修改运行站点，不自动迁移旧站点或业务数据。
