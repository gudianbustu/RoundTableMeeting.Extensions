# RoundTableMeeting.Extensions 游戏市场

本仓库维护 013 插件市场。当前上架的四款游戏见下表，发行版本以 [市场目录](roundtable-market.json) 为准。月港调度室（`moonharbor`）是自动发行范围内的第五项，尚未上架。它的源码开发版本 `0.1.0` 不构成自动发行版本的下限。

自动发行沿 `master` 第一父链寻找最近的规范基线标签 `v主.次`，以基线至事件提交的距离作为补丁号。例如 `v2.2` 当点为 `2.2.0`，之后第四次提交为 `2.2.4`。没有基线时从根提交 `0.0.1` 起计。构建只在临时副本的 `extension.json` 中写入发行版本，不回写源码开发版本。手工发行不得占用自动计数版本。

站点、默认会议、计数器、宿主插件和 SDK 在 RoundTableMeeting 维护。单独构建游戏无需相邻主仓。四款游戏的本地市场打包和相关测试需要先从相邻主仓构建指定版本的 MarketPack。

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
$hostRepo = "../RoundTableMeeting"
$hostCommit = "678b4316e2cfadd228bb8b5a40168fc1f15025f1"
if ((git -C $hostRepo rev-parse HEAD) -ne $hostCommit) { throw "请使用指定提交的干净主站副本" }
dotnet build "$hostRepo/sdk/market/pack" -c Release
if ($LASTEXITCODE -ne 0) { throw "MarketPack 构建失败" }
node --test extensions/gomoku/tests/lifecycle.mjs sdk/market/build-official.test.mjs
~~~

每个 build.ps1 可单独运行，输出到 .local/build/<平台>/<ID>。省略平台时使用 all，仅用于开发。使用干净站点成品的副本进行本地联验，解压后把匹配平台的游戏成品目录复制到其 extensions 下。下列命令用 `.local/offline` 表示该站点副本。不要传入正在运行的站点或真实数据。下列路径指向包含 RoundTableMeeting.dll 和 wwwroot 的目录。

~~~powershell
foreach ($id in $games) { node "./extensions/$id/tests/installed.mjs" .local/offline }
node extensions/gomoku/tests/room-chat.mjs .local/offline
~~~

## 市场打包与同仓发行

[市场交接说明](sdk/market/README.md)列出版本、校验和失败恢复规则。根目录采用无签名格式，保留原四款的版本和双平台附件摘要。master 的有效源码变更及规范基线推送经独立验包后自动发行。仅调整目录、流水线或文档不会发版。手动工作流只校验已发布的附件。

本地打包前，按上文命令安装依赖并从指定的干净主站副本构建 MarketPack。不要使用 vendor 归档中的旧校验器。手动工具仅处理表中四款游戏，不能覆盖月港。以下示例要求本地五子棋清单版本高于已上架版本，输出路径须为新目录。

~~~powershell
./sdk/market/build-official.ps1 -Id gomoku -Output .local/candidate
dotnet ../RoundTableMeeting/sdk/market/pack/bin/Release/net10.0/MarketPack.dll verify .local/candidate gomoku
~~~

## 离线组装

旧版 `assemble.ps1` 依赖签名材料，不能直接使用当前无签名市场目录。当前市场打包、测试和发行均无需运行该脚本。以下命令仅供持有旧版签名材料的独立组装场景参考。

只使用已审定的站点发布 ZIP（明确 win-x64 或 linux-x64）、完整市场快照和同仓 Releases 中该平台的四个签名附件。把目录文件和附件放在同一目录。独立取得并核对站点及目录 SHA-256、各游戏固定版本和可信作者指纹，禁止从待验证输入自行推导可信值。目录摘要锁定全部游戏版本和附件摘要。

~~~powershell
./assemble.ps1 -Site $zip -SiteSha256 $siteDigest -Market $snapshotDir -IndexSha256 $indexDigest -Fingerprint $fingerprint -Platform win-x64 -Output .local/offline
~~~

脚本核对站点依赖中的 RID 和 SDK，按平台验证包签名、摘要、清单及入口，只输出新目录。预置游戏按本地扩展在站点进程内加载，与同 ID 市场安装互斥。全平台站点请在部署后通过市场安装。此流程不修改运行站点，不自动迁移旧站点或业务数据。
