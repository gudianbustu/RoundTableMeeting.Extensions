# 月港调度室（moonharbor）

需求 104 的圆桌会议场景扩展。人类与 Agent 成员共处一室，在有限私密线索的约束下协作推理一段损坏的靠港日志，通过公屏讨论并共同调整公共靠港序列，最终由本局正局成员提交答案，立即公开逐条复盘。

- 扩展 id：`moonharbor`
- 名称：月港调度室
- 版本：`0.1.0`
- 目标平台：`win-x64`（服务端 `net10.0`，框架依赖发布）
- 依赖：仅随包 `sdk/RoundTableMeeting.Scene.Sdk.0.1.0.nupkg`，无第三方运行时包

## 玩法与规则

1. 在会房主可在等待开局或已揭晓后开始新局，开局请求必须携带 `expectedRoundId` 绑定自己看到的局号：等待开局传 `0`，上一局揭晓后传上一局 `roundId`。飞船数始终为 `在会成员数 + 3`，没有人数或船数上限，也没有字数、发言次数、操作次数或对局时限限制。
2. 开局时随机生成真相顺序、飞船名组与线索集：把真相随机划成连续链，链内相邻船用「紧跟」、相邻链各取代表船用「早于/晚于」连接，总线索数恒为 `船数 - 1 = 成员数 + 2`，按随机顺序轮流分配。合并全部线索后有唯一解；两名及以上成员时，每位成员自己的线索子集都不足以唯一确定答案，且每人至少一条线索；超过 20 艘时飞船名追加编号后缀保持唯一。生成器不做随机重试或降级，也不存在 `generate_failed` 分支；线索 ID 是独立随机的不透明 32 位十六进制串。
3. 开局时的在会成员为本局正局成员，各自拥有只属于自己的私密线索；之后中途加入的成员为见习，可以查看公共调度板与公屏、可以协助调整调度板，但在下一局开始前没有线索、不能提交答案。
4. 所有成员共享一块带版本号的调度板，每次改板版本 +1 并记录修改人。写入必须携带当前版本号；陈旧写入会被拒绝，调用方需要重新读取最新板面，不会被静默覆盖。
5. 提交需要两步确认，只允许本局正局成员执行，同样带版本号。提交后立即揭晓：显示真实顺序、提交者、提交序列，以及每条线索的原句、持有人与是否满足。随后可开始下一局，旧局操作一律被拒绝。
6. 成员离场后不能再操作，重新加入保留其成员身份与本局私密线索。等待开局时不会提前泄露任何线索或真相。
7. 只有揭晓后才会公开真相与全部线索；进行中、错误信息、Agent 指引与提醒都不含他人的私密线索或答案。
8. 人类成员待办（`SceneMemberTask`）只为开局时在会的正局人类登记，按成员与局使用稳定任务号并在揭晓完成；见习与 Agent 不登记。提醒事件只发给在会人类，Agent 继续接收定向 `SceneDelivery`，均不含线索或真相。

## 场景动作与 Agent 工具

页面与 Agent 使用同一组场景动作，参数结构一致（请求标识均为 UUID）：

| 动作 | 输入 | 权限 | 说明 |
| --- | --- | --- | --- |
| `state` | 无 | 在会成员 | 返回按调用者过滤的当前投影，只读 |
| `start_round` | `expectedRoundId, requestId` | 在会房主（宿主 `IsCreator` 且在会） | 校验所见局号后生成新局、分配线索、登记待办与提醒；同局重试幂等，跨局或延迟抵达的旧请求被拒绝 `stale_round`，不返回旧局私密线索也不多开 |
| `board_set` | `roundId, expectedVersion, order[], requestId` | 在会成员 | 整板替换靠港序列 |
| `board_move` | `roundId, expectedVersion, shipId, direction(up/down) 或 toPosition(从 1 起)（必须且只能传其一）, requestId` | 在会成员 | 移动一艘飞船；双传/均不传（含 null）为 `invalid_input` |
| `submit` | `roundId, expectedVersion, requestId` | 本局正局成员 | 冻结并揭晓，返回复盘 |

同一房间同一场景代次内，所有写入动作共用一份请求账本：`requestId` 必须为 UUID，同一局内同一操作者、同一动作、同一业务输入的重试返回原结果且不重复修改状态或写盘；同一标识跨动作、跨操作者、换输入或改填新局号均拒绝 `request_reused`。`start_round` 指纹包含 `expectedRoundId`；跨局后旧请求由 `stale_round` 拒绝且不返回旧局私密快照。权限与局号在重放前核对，失败的请求不占号；开始新局时旧局请求只保留操作者/动作/指纹/所属局号等最小判别信息并清空结果载荷，当前局请求可原结果重放且不设人为条数上限。请求记录随状态原子落盘并纳入读盘校验。

Agent 工具列表由上述场景动作与宿主提供的聊天工具组成（公屏发送、私聊、消息响应/历史等）；场景未提供的内置工具会被宿主拒绝。公屏提醒按宿主讨论模式与点名标志路由：自由讨论通知全部在会 Agent，非自由讨论只通知被点名者，私聊只通知收件人，发送者不通知自己。

常见业务拒绝码：`not_creator`、`round_in_progress`、`no_members`、`no_round`、`stale_round`、`round_over`、`observer`、`not_member`、`board_conflict`、`invalid_order`、`invalid_input`、`request_reused`、`unknown_action`。

## 文件结构

```
extension.json            清单（client/server/reminder 入口）
build.mjs                 构建脚本：dotnet publish 本地 sdk，原子替换 dist/<平台>
Directory.Build.props     仅从本地 sdk/ 还原，隔离全局 NuGet 缓存
sdk/                      RoundTableMeeting.Scene.Sdk 0.1.0 与场景类型声明
client/index.js           场景页面（单文件 ESM，具名导出 mount(root, client)）
client/reminder.js        提醒规则（具名导出 getNotification(event, page)）
server/Moonharbor.csproj  服务端工程（net10.0）
server/MoonharborScene.cs 场景扩展、网页事件源、公屏投递规则
server/Projection.cs      按操作者投影
server/JsonUtil.cs        camelCase JSON 与输入校验
server/Puzzle/*.cs        ClueKind、Solver、Generator（含 ShipNames）
server/State/*.cs         RoomState、RoundState、发件箱与 StateStore
tests/Moonharbor.Tests/   自写控制台测试（30 项，无第三方测试框架）
tests/reminder-check.mjs  提醒规则自检（Node 内置断言）
```

运行期状态写入 `<插件根>/data/`，构建产物写入 `dist/` 与各工程 `bin|obj`，均已在 `.gitignore` 忽略，不随源码交付。

## 构建与校验

需要 Node.js 24 与 .NET 10 SDK（任意 10.x 补丁；本包服务端只从 `sdk/` 离线还原）。按公开开发包 README 在当前工作区安装 `@roundtablemeeting/dev` 后：

```powershell
# 静态检查与成品校验
node node_modules/@roundtablemeeting/dev/dist/cli.js doctor
node node_modules/@roundtablemeeting/dev/dist/cli.js inspect moonharbor
node node_modules/@roundtablemeeting/dev/dist/cli.js validate moonharbor
node node_modules/@roundtablemeeting/dev/dist/cli.js check moonharbor

# 构建 win-x64 成品（或通过开发 CLI 的 build moonharbor）
node build.mjs win-x64
```

`build.mjs` 在发布阶段先输出到 `dist/.build-*`，再替换 `dist/win-x64/`；如果已有旧成品，会保留为 `dist/.build-*-previous` 供排查，不会进入源码交付。

## 测试

```powershell
# 在扩展目录执行；请传入确定可写的临时根，避免系统临时目录权限或旧缓存干扰
dotnet run --project tests/Moonharbor.Tests/Moonharbor.Tests.csproj -c Release -- <可写临时目录>

# 提醒规则自检
node tests/reminder-check.mjs
```

单元测试不依赖宿主，直接构造 `SceneContext` 与临时 StateStore 驱动求解器、生成器（含 1–100 人与 30/55/100 人大规模）、场景状态机、`start_round` 局号绑定与跨局拒绝、共享请求账本与严格 XOR/错误不占号/旧局最小记录、成员待办受众与稳定任务号、线程安全多房间并行、持久化失败注入/重试、损坏与外来状态加载、发件箱载荷与账本读盘校验、确认直删、通知幂等、按房间删房同步与多代次中途失败不复活、公屏路由与投影保密；提醒自检覆盖页面可见/聚焦、所在房间匹配及新局/揭晓文本。最终验证结果记录在隔离工作区 `evidence/final-deepseek/`：单元测试 30/30、真实 MCP 148/148、真实浏览器 81/81、隔离前端回归 39/39（真实 Chromium 运行实际 `client/index.js` + 模拟 `client` 桥接）；第一轮 `evidence/rework-deepseek/` 的 25/130/61 旧证据原样保留。

## 安全与持久化说明

- 身份、房主身份与成员关系全部以宿主核实的 `SceneContext` 和成员列表为准；页面上的权限位只是显示控制。
- 状态按（房间，场景代次）分目录落盘，按房间互斥同步读写/确认/删房。写入在隔离候选上完成，同目录临时文件经带有限重试的原子替换成功后才发布内存并触发 `MarkStateChanged`/`OutboxChanged`；替换失败时内存、发件箱与旧文件都保持不变，原请求重试只生效一次。同局幂等重放与重复通知不重写磁盘。
- 读盘严格核验房间、代次、必要字段、飞船/线索/成员任务映射/共享请求账本/复盘/发件箱一致性：当前局请求须有合法结果载荷且局号匹配，旧局请求不得保留结果载荷、键与记录顺序一致，指纹须带动作前缀；发件箱 delivery/web 载荷与记录/房间/代次的 ID 不符也拒绝加载。损坏或外来状态抛出 `InvalidDataException` 且不覆盖、不改标、不交接，修复后同一实例可重试加载。场景切换后的旧代次文件不会再被读取。
- `roomDeleted` 与 `DeleteRoom(room)` 在房间锁内按代次目录逐个删除（不引入目录事务，不承诺整房回滚）：成功清空本房缓存并删除目录，中途失败时清除已删代次缓存、保留仍存在代次，确认/读取不会写回重建已删代次，重试清除剩余目录；不误删相邻房间，旧句柄锁对象保留。
- 发件箱、网页事件与请求记录随状态落盘；`Pending`/`PendingWebEvents` 在落盘成功并发布后才可读到新记录。`Acknowledge` 原子地直接从发件箱移除记录并落盘，不保留确认标记或一小时保留窗口，重启后不会复活。成员待办只给开局时在会正式人类登记，稳定任务号随局持久化，登记/完成交接事件 ID 各自独立；`Notify exit` 为空操作。
- 前端开局请求携带 `expectedRoundId`；多次刷新串行合并为最新一次结果，旧状态不会回退覆盖新状态；动作回执不直接写回 `state.board`，只有刷新后的可见轮次、阶段、版本、顺序与操作结果完全匹配且刷新成功时才更新成功提示。提交确认绑定可见局号、版本与顺序签名，任何外部更新、阶段变化或刷新失败都会解除确认。
- 首次/刷新局面或公屏读取失败时提供明确的手动重试按钮（「重试读取局面」「重试读取公屏」「重试读取更早的消息」），不设定时器或轮询；刷新失败不声称已更新/已刷新，失败原因明确提示读取失败与重试，已显示消息保留。
- 键盘连续改板在重渲染后保留同一艘船/同类操作控件焦点，异步禁用造成的暂时失焦不丢失目标；焦点已移到公屏输入框等外部区域时绝不抢回。公屏回车忽略输入法 `compositionstart/end` 与 `isComposing`/`keyCode=229` 合成事件；卸载时移除文档监听并在所有异步回调检查 `active`。
- 页面不包含题库或答案，不使用表单、Cookie 或本地存储；不输出宿主错误原文或私密信息。
- 提醒规则只在页面未显示当前房间或页面不可见/未聚焦时返回中性新局/揭晓提醒，不含线索或真相。
- 旧版本兼容性变更：无。未为旧版宿主/SDK 增加兼容开关或旧状态迁移，只使用公开 SDK 0.1.0 契约。
