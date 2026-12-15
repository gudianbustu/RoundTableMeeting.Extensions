# 需求 104 实施记录：月港调度室

- 需求：`docs/需求分析/月港调度室.md`
- 设计：`docs/plans/006-月港调度室/design.md`
- 测试计划：`docs/plans/006-月港调度室/testPlan.md`
- 扩展目录：`extensions/moonharbor/`

## 1. 阶段说明（分别报告）

### 阶段一：既有隔离工程（由先前实施阶段完成，保留原证据）

在 `.local/moonharbor-104/` 隔离工作区完成了需求分析、设计文档、扩展骨架、首版服务端/前端实现和自写单元测试。该阶段留下了 `evidence/core-scenario.txt` 等早期证据，以及 `tools/` 下的旧实验脚本。早期 `core-scenario.txt` 的 6 通过/2 失败来自旧测试脚本对工具数量与投影结构的错误预期，不是服务端规则失败；旧脚本未在本阶段复用，也未删除该证据。

### 阶段二：前序 DeepSeek 收尾与真实验收（保留原证据）

前序轮在隔离工程内复核了状态、删除、持久化、幂等、投影与前端交互，补全聊天分页/重连/去重、成员状态显示和提醒自检；使用公开开发 MCP 与真实本地回环站点（无头 Chromium、独立上下文）完成 122 项 MCP 场景断言与 59 项浏览器断言；在原生完整权限下运行 18/18 单元测试与 13 项提醒断言。原证据保存在 `evidence/deepseek/`，本轮未修改、未删除。

### 阶段三：第一轮合并返工（本轮 DeepSeek 实施者）

本轮按合并审查意见在隔离工程内完成返工，并重新构建、运行全部验收：

- 重写题目生成器与求解器：去掉 10 船/人数上限、随机失败重试、`GeneratorException` 与 `generate_failed`；改为随机连续链 + 邻链代表船前后关系的线性构造（线索总数恒为 N-1 = 成员数+2），每位成员至少一条，M≥2 时单人子集必不唯一；线索 ID 改为独立随机不透明 32 位十六进制；求解器改为链收缩 + 拓扑排序判定无解/唯一/多解（O(N+约束)，无 32 位掩码与阶乘枚举），支持 33/58/103 船及 1/2/7/30/55/100 人生成验证。
- 重做 `start_round` 契约：必须传 `expectedRoundId` 绑定操作者所见局号（首次 0，之后上一局 `roundId`）；先按宿主 `IsCreator` 与在会成员列表鉴权（已离会/无成员记录也拒绝）；同局同请求（含同局揭晓后）幂等返回原结果且不写盘、不多开；跨局旧请求与旧页面延迟请求拒绝 `stale_round`，不返回旧局私密线索也不多开；同请求改带不同局号拒绝 `request_reused`；30 人场景开局突破旧 10 船上限。
- 重写 `StateStore`：按房间永久锁对象同步全部代次；隔离候选上完成校验/修改/请求记录/发件箱，原子落盘成功后才发布内存并触发 `MarkStateChanged`/`OutboxChanged`；幂等重放与重复通知不重写磁盘；原子替换对杀毒/索引短时占用做有限重试，持续失败保留旧状态；读盘严格校验房间/代次/必要字段/飞船/线索/请求/复盘一致性，损坏或缺字段或外来状态抛 `InvalidDataException`、不覆盖不改标、修复后可重试；`Acknowledge` 直接从落盘发件箱移除记录（删掉 1 小时保留与 `Acknowledged` 字段），确认/通知失败可重试且不重复；`DeleteRoom` 按房间同步在途读写/确认，失败可重试、不误删相邻房间、锁对象不丢弃避免旧句柄复活。
- 前端 `client/index.js`：`start_round` 发送 `expectedRoundId`；刷新循环串行合并为最新一次并在循环自身 `finally` 同步清空句柄（修复微任务间隙复用已结束 Promise 漏取最新状态的竞态）；旧状态按成员/roundId/阶段/版本拒绝回退；回执绝不写回 `state.board`，只有权威刷新后可见轮次/阶段/版本/顺序与该操作结果匹配才更新成功提示；提交两步确认绑定可见局号/版本/完整顺序签名，编辑、外部更新、阶段/局变化自动解除；进行中/冻结控件在重绘时也按 `editing`/`canEdit` 禁用；卸载后所有异步回调检查 `active`，不再更新 DOM 或发新请求。
- 新增/更新测试与真实验收：单元测试 25 项（含可控锁文件故障、损坏/外来状态、通知/确认失败、删房并发与失败重试、start_round 契约、30 人局、大编号求解器）；真实开发 MCP 130 项；真实浏览器 61 项（含 CDP 网络延迟制造的两次成功写 + 陈旧回执真实竞态），最终均 0 失败；新证据在 `evidence/rework-deepseek/`，旧证据原样保留。
- 同步更新包内 README、需求分析、设计、实施记录与测试计划；旧版本兼容性变更：无（未增加旧状态迁移、兼容开关或宿主/开发包内部依赖）。

### 阶段四：第二轮合并返工（本轮 DeepSeek 实施者）

本轮继续在隔离工程内按第二轮审查意见完成返工，重新构建并运行全部验收：

- **共享请求账本**：以 `RoomState.Requests`（`Dictionary<Guid, RequestRecord>`）与 `RequestOrder` 取代原 `Round.Requests`/`StartRequests`，并移除 `Round.TaskId`；`RequestRecord` 记录操作者、动作、业务输入指纹、所属局号、当前局结果与时间。`start_round`、`board_set`、`board_move`、`submit` 共用同一账本；权限与局号在重放前核对，失败请求不占号，指纹不一致拒绝 `request_reused`，旧局原请求拒绝 `stale_round` 且错误不含旧私密快照。`board_move` 严格校验 `direction`/`toPosition` 仅传其一（字段存在性判断，双传/均不传含 null 均 `invalid_input`）。开始新局时将旧局请求的 `ResultJson` 清空为仅最小判别信息，再记录新局请求；核对顺序为 `start_round` 先鉴权房主；`board_set`/`board_move` 先经 `RequireCurrentRound` 校验输入局号与在会成员，再解析 `requestId`/`expectedVersion`/动作参数并构造指纹，随后查账本校验操作者/动作/指纹与记录局号并原样重放，最后才对新请求校验版本/阶段/移动边界或排列；`submit` 先解析 `requestId`，经 `RequireCurrentRound` 与见习提交权限检查后才查账本重放；`StateStore` 读盘校验账本键/顺序/动作/指纹/局号及当前局结果、旧局无结果载荷，并校验发件箱载荷与记录/房间/代次一致；`Pending` 再核对。
- **成员待办与通知**：`Round.MemberTasks` 在开局时为本局全体正式人类成员（即开局时在会的 `human` 成员）登记稳定 Guid 任务号，Agent 与中途加入的见习都不登记；开局 `SceneMemberTask.Register` 按这些正式人类入队，揭晓 `SceneMemberTask.Complete` 遍历本局全体正式人类（`round.Members` 中 `type == "human"`，因此包括中途已离会的原正式人类），登记与完成使用同一稳定任务号、各自生成独立事件 ID，跨重启/重放保持身份且不重复交接。提醒（`SceneReminder`）与成员待办分离：开局提醒发给开局在会的正式人类；揭晓提醒只发给揭晓时当前仍在会的人类（包含中途加入的见习，不含已离会者）。Agent 不作为成员待办或提醒受众，继续接收定向 `SceneDelivery`（开局/改板/揭晓仅发给当前在会 Agent，指引不含线索/真相）。`Notify exit` 为空操作；通知失败不发布候选。上述受众差异（含中途离会 Carol 仍完成原待办、中途加入见习 Eve 只收揭晓提醒且不登记待办、Agent 定向 SceneDelivery）由单元测试 `Scene_MemberTaskAudience` 覆盖。
- **删房与并发**：`DeleteRoom` 按代次目录逐个删除，不引入目录事务/整房回滚；成功时清空本房缓存，中途失败时清除已删代次的缓存并保留仍存在的目录，确认/读取不会把已删代次缓存写回重建，重试清除剩余代次。场景去掉实例级 `Random` 字段，开局使用线程安全 `Random.Shared`，并增加多房间并行压力回归。
- **前端**：新增「重试读取局面」「重试读取公屏」「重试读取更早的消息」手动重试入口，不引入定时器/轮询；刷新失败不显示已刷新/已更新文案、不写回调度板，并解除已进入的提交确认；错误原因在刷新失败时明确提示手动重试。修复 `setBusy(false)` 边缘按钮误启用；调度板重绘捕获并恢复同一艘船/同类控件焦点，焦点已移到公屏等区域时不抢回，异步禁用期间保留待恢复目标；卸载时移除文档级监听并保留全路径 `active` 守卫。公屏读取失败改为手动重试并保留旧消息；`loadChat` 失败不再自动重试；输入法增加 `compositionstart/end` 标记并忽略 `isComposing`/`keyCode=229` 的 Enter。
- **测试与证据**：单元测试扩展为 30 项；真实开发 MCP 148 项；真实本地回环站点浏览器 81 项；新增隔离前端回归 39 项（真实 Chromium 运行实际 `client/index.js`，宿主 `client` 桥接为模拟合约，已明确标注）。最终证据在 `evidence/final-deepseek/`，前序 `evidence/deepseek/` 与 `evidence/rework-deepseek/` 原样保留；同步更新需求分析、设计、实施记录、测试计划与包内 README；旧版本兼容性变更：无。

### 阶段五：第三轮合并返工（本轮 DeepSeek 实施者）

本轮按第三轮审查意见在隔离工程内先复现、再修复并重跑全部验收：

- **边界焦点与迟到回执**：调度板重绘时继续按飞船/操作控件记录待恢复焦点；操作进行中控件被 `setBusy(true)` 暂时禁用期间保留意图，忙碌结束后原控件可用则归还原控件，若原控件因到序列边界仍禁用则退到同一艘飞船行（`<li tabindex="0">`）并清空待恢复意图。用户主动聚焦公屏、其他船行或其他区域时（`pointerdown` capture / `focusin`）清除待恢复意图，迟到回执与刷新分支不再抢回焦点；恢复前再次核对当前焦点仍在同一船行。补充真实浏览器两端键盘操作、反向继续移动、中间行正常控件、CDP 延迟下主动移焦到其他行/公屏及隔离脚本 G4/G4b/G5 回归。
- **无局面首读失败状态**：`refresh()` 在尚无有效状态时失败会把阶段文本设为「局面读取失败」、成员区域设为「成员未加载」，不残留「正在读取」；已有有效局面的刷新失败继续保留原阶段/成员、显示手动重试并解除已进入的提交确认；手动重试成功后由权威状态恢复阶段、成员并隐藏重试按钮。真实浏览器与隔离脚本均覆盖失败和恢复断言。
- **揭晓复盘读盘校验**：`StateStore` 读盘校验新增：提交者须属于本局正式成员；提交序列须等于冻结调度板；`Correct` 须等于提交序列是否等于真相；每条 `Satisfied` 用提交序列按与提交时相同的 `Solver.Satisfied` 语义重算。正确与错误答案均可合法加载；单独篡改提交者、冻结板/提交序列、`Correct` 或任一 `Satisfied` 均抛 `InvalidDataException` 拒绝加载，不覆盖原文件、不缓存坏状态，修复原文件后同一实例可重试成功。新增单元用例使总数达到 31 项。
- **文档按源码校正**：按 `MoonharborScene` 实际顺序修订设计文档中 `board_set`/`board_move` 的权限、局号、参数指纹与重放顺序；按 `StartRound`/`Submit` 源码区分开局正式人类待办（Agent/见习不登记）、揭晓完成覆盖全体原正式人类（含中途离会者）、开局/揭晓在会人类提醒（揭晓提醒含见习）与 Agent 定向 `SceneDelivery` 通知。明确隔离前端脚本是实际 `client/index.js` + 模拟 `client` 桥接，不等同真实宿主传输或真实联调。
- **测试与证据**：基线复现保存在 `evidence/round3-deepseek/repro-focus.txt`、`repro-unit.txt`、`repro-isolated.txt`；最终构建/单元/CLI/提醒、真实开发 MCP、真实本地回环站点浏览器与隔离前端回归证据均保存在 `evidence/round3-deepseek/`（单元 31/31、MCP 148/148、真实浏览器 92/92、隔离前端 53/53，另含 `repro-focus.png` 与 5 张最终场景截图）；前序 `evidence/deepseek/`、`evidence/rework-deepseek/`、`evidence/final-deepseek/` 原样保留。交付文件范围内本轮只修改 `client/index.js`、`StateStore.cs`、`tests/Moonharbor.Tests/Program.cs` 与设计/实施/测试计划三份文档，未改包内 README、需求分析或其他文件；旧版本兼容性变更：无。

各阶段共同的边界：真实大模型 Agent 的自主讨论/决策质量不属于本扩展的确定性验收范围；打包签名、发布与市场配置由作者按公开流程完成，本轮未执行。

## 2. 交付内容

```
extensions/moonharbor/
  extension.json          清单：id moonharbor，版本 0.1.0，client/server/reminder
  build.mjs               脚手架构建脚本（本地 sdk 离线还原，原子替换 dist/win-x64）
  Directory.Build.props   脚手架还原配置（仅本地 sdk/）
  .gitignore              忽略 dist/、data/、构建产物
  sdk/                    RoundTableMeeting.Scene.Sdk 0.1.0 nupkg 与 scene.d.ts
  client/index.js         单文件 ESM，具名导出 mount(root, client)
  client/reminder.js      具名导出 getNotification(event, page)
  server/Moonharbor.csproj
  server/MoonharborScene.cs
  server/Projection.cs
  server/JsonUtil.cs
  server/Puzzle/*.cs
  server/State/*.cs
  tests/Moonharbor.Tests/  自写控制台测试工程（无第三方测试框架）
  tests/reminder-check.mjs 提醒规则自检
  README.md
docs/需求分析/月港调度室.md
docs/plans/006-月港调度室/{design,impl,testPlan}.md
```

不交付 `dist/`、`server/bin|obj`、`tests/**/bin|obj`、`data/`、`node_modules/`、临时测试根目录或 `verify/` 验证脚本。

## 3. 服务端实现要点

### 3.1 场景与动作

`MoonharborScene` 同时实现 `ISceneExtension`、`ISceneWebEventSource`、`ISceneChatDeliveryRule`，注册五个同名场景动作：

- `state`：只读投影，经 `WithLock(..., save:false)` 读取当前缓存或加载状态，不写盘。
- `start_round`：参数为 `expectedRoundId`（非负整数，必填）与 `requestId`（UUID）。先校验 `context.IsCreator` 且操作者存在于当前成员列表并处于 `Joined`，否则 `not_creator`；分别校验请求标识与局号后，在隔离候选上执行。已有请求记录时先按 `actor` + 指纹 `start_round:{expectedRoundId}` 校验（不一致 `request_reused`），再解析原结果中的 `roundId`，必须等于当前局号否则 `stale_round`；通过则返回原结果且 `Changed=false`（不写盘、不标记状态变化）。新请求要求 `expectedRoundId` 等于当前局号（无局为 0，否则 `stale_round`），进行中则 `round_in_progress`，在会成员为空则 `no_members`；随后 `Generator.Generate(M, Random.Shared)` 使用线程安全随机源生成线索（N=M+3），创建局号 `RoundCounter+1`、船 id 1..N、线索 ID 保持不透明随机串、成员/线索条数/持有者，为本局开局在会的正式人类登记成员待办并发出开局提醒（Agent 与中途见习不登记待办）、向在会 Agent 定向投递开局指引，并写入 `moonharbor.changed` 网页事件；开始新局前先将旧局请求记录的 `ResultJson` 清空，再在共享 `Requests`/`RequestOrder` 记录新局请求结果。结果 `RoundSummary` 只包含调用者自己的线索快照。无随机重试或 generation_failed 异常分支；生成器内部不变量失败视为实现缺陷抛出。
- `board_set` / `board_move`：在会成员（含见习）修改公共调度板，`expectedVersion` 必须匹配；`board_move` 必须且只能传 `direction` 或 `toPosition` 之一（同时传/都不传均 `invalid_input`）；指纹包含动作、局号、预期版本与完整业务输入，成功后版本 +1、记录修改人，给其他在会 Agent 投递中性调度板提醒；幂等重放返回 `{roundId, board}` 且不写盘/不通知。
- `submit`：仅本局正局成员可提交，要求 `expectedVersion` 匹配；冻结调度板、计算正确性、按全部线索生成 Checks（ClueId/持有人/是否满足），揭晓并返回 `{roundId, review}`；给揭晓时仍在会的人类（含中途加入见习）入队揭晓提醒、为开局登记的全体正式人类（含中途离会的原正式人类）按稳定任务号完成待办、给当前在会 Agent 定向揭晓指引；幂等重放返回原复盘且不重复写盘/通知。

所有写入动作通过 `Mutate`：`WithLock(..., commitWhen: outcome => outcome.Changed)` 提交成功后，才调用 `context.MarkStateChanged()`；随后 `NotifyOutbox` 读取已发布状态的 `PendingSinceNotify` 并触发 `OutboxChanged`。共享 `Requests` 与 `RequestOrder` 不设条数上限、不逐出旧记录；仅成功写入候选状态才记账，失败请求不占号；读盘严格校验当前局/旧局结果载荷与顺序。

### 3.2 出题与求解

`Generator.Generate(M, random)` 无人数上限：N = M + 3，船名超出 20 个基础词表后追加 `·k` 唯一后缀；随机真相后随机切分成 2..N-1 条非空连续链；链内每条相邻边生成 `ImmediatelyAfter` 线索，相邻链各随机选代表船生成 `Before` 或镜像 `After` 线索；线索总数恒为 N-1 = M+2，打乱后按 `i % M` 分配持有者（每人至少一条，M≥2 时每人至多两条）。链内相邻+邻链代表边保证合并唯一解且每条线索必要；M≥2 时每人所有线索是全部线索的真子集，故单人子集必多解。生成后用 `Solver.Classify` 复核（不通过抛内部 `InvalidOperationException`，不做重试/降级）；每条线索 ID 用 `Guid.NewGuid().ToString("N")` 独立随机生成；乱序随机且保证不等于真相。`GeneratedPuzzle` 为 `(ShipNames, Scrambled, Truth, Clues)`，不再有 `Attempts`。

`Solver.Classify(n, constraints)` 将 `Adjacent(x,y)` 收缩为紧跟链并检查越界/自相邻/未知类型/冲突后继前驱/相邻环；`Before` 映射到链 DAG（同链要求索引递增，否则无解）；Kahn 拓扑排序遇环 `Unsat`，任一时刻多个零入度 `Multiple`，否则 `Unique`；线性于 N+约束，无位掩码。`CountSolutions(limit<=2)` 直接复用 `Classify`；`FindSolutions` 在链 DAG 上按上限做有界 DFS 并展开链，避免阶乘枚举；`Satisfied` 保持逐条验证语义。示例题、小规模暴力交叉验证、非法相邻/矛盾/环、33/58/103 船链均在单元测试覆盖。

### 3.3 状态、持久化与生命周期

- `StateStore` 以 `ConcurrentDictionary<room, RoomBucket>` 保存每房间永久锁与代次状态缓存；同房间所有代次、读写、确认、删房共用该锁，不同房间独立。写入在 JSON 深拷贝候选上完成，`Save` 先写同目录带 GUID 临时文件并原子替换（对短时占用有限重试；持续失败抛出），成功后才将候选发布到缓存。`commitWhen` 为 false（幂等重放/重复通知）时不落盘不发布。失败时内存、磁盘、发件箱、MarkStateChanged/OutboxChanged 均保持旧状态，原请求重试只生效一次。
- `Load` 解析并严格核验房间/代次归属、必需属性（含 `requests`/`requestOrder` 与 `memberTasks` 映射）、轮次/阶段/飞船/成员/线索/调度板/请求账本/复盘/发件箱一致性；账本需键与顺序一致、操作者非空、动作合法、指纹带动作前缀、所属局号在范围内，当前局记录必须含合法结果 JSON 且 `roundId` 匹配，旧局记录不得保留结果载荷；已揭晓复盘须校验提交者属于本局正式成员、提交序列等于冻结调度板、`Correct` 等于提交序列是否等于真相、每条 `Satisfied` 按提交序列与 `Solver.Satisfied` 重算（正确/错误揭晓均可合法加载），单独篡改这些标记即拒绝加载；发件箱与 `Pending<T>` 校验载荷反序列化后的 `Id`/`Room`/`Generation` 与记录和状态一致。损坏、缺字段、外来状态或载荷不符抛 `InvalidDataException`，不覆盖文件、不改标、不缓存空状态、不交接；修复后同一实例可重试。`EnsureAllLoaded` 只在完整扫描成功后设置加载完成标志，损坏导致失败后下次调用重试。
- 数据写入 `<插件根>/data/rooms/<房间>/<代次>/state.json`，UTF-8 无 BOM；场景切换产生新代次并保留旧文件但不再读取；`roomDeleted` 通知调用 `DeleteRoom(room)`，在房间锁内按代次目录逐个删除（不引入目录事务，不承诺整房回滚）：成功时清空本房缓存并删除空目录，失败时移除已删代次缓存、保留仍存在代次的缓存与原文件，确认/读取不会复活已删代次，重试清除剩余目录；不影响相邻房间，旧句柄锁对象保留，精确 GUID 目录不误伤相邻房间。
- 发件箱与网页事件随状态落盘；`PendingSinceNotify` 是 `[JsonIgnore]` 内存标志，提交成功后 `TakePendingNotify` 才消费并触发 `OutboxChanged`；`Acknowledge(eventId)` 扫描已加载缓存，克隆删除命中的记录，落盘成功后才替换缓存，记录直接从落盘 JSON 移除，无 `Acknowledged` 字段或保留时间；重启后不复活，失败可重试。
- 通知幂等：`enter`、`memberJoined` 按（成员，离场代次）去重；重复通知跳过写盘，写入失败不发布候选且重试只产生一次投递；`exit` 为空操作，`memberLeft`/`agent.activity` 无副作用；成员待办只给开局时在会正式人类登记，揭晓完成为全体原正式人类（含中途离会者）完成；开局提醒发开局在会人类、揭晓提醒只发揭晓时在会人类（含见习）；Agent 继续走定向 `SceneDelivery`（仅当前在会 Agent）。

### 3.4 投影与保密

`Projection` 按调用者实时投影：身份/角色/权限取自宿主核实的 `SceneContext` 与 `GetMembers`，正局身份来自本局成员名单，见习身份为在会但不在本局名单。进行中只返回调用者自己的线索；线索对象含不透明随机 ID、句式、两艘船与文本；真相、他人线索、核对结果只在揭晓后进入 `review`。等待开局与离场状态不暴露旧线索。错误文本、Agent 指引、提醒事件均不含线索原文或答案。

### 3.5 聊天路由、网页事件与提醒

- `ISceneChatDeliveryRule`：自由讨论公屏通知全部在会 Agent；非自由讨论只通知被点名 Agent；私聊只通知作为收件人的 Agent；发送者自己不收。
- Agent 工具列表由场景动作与宿主内置聊天工具（公屏发送/私聊/历史等）组成；场景未提供的内置 Agent 工具由宿主返回"当前场景未提供该 Agent 工具"。
- 网页事件 `moonharbor.changed` 携带 `{roundId, version, phase}`；另有成员待办（开局为本局正式人类登记、揭晓为全体原正式人类含中途离会者按同一稳定任务完成，交接事件 ID 各自独立）、开局提醒（开局在会人类）、揭晓提醒（揭晓时在会人类，含见习）与聊天事件由宿主流转；Agent 的开局/改板/揭晓/公聊靠定向 `SceneDelivery` 而非网页待办/提醒，这些事件与指引均不含私密线索或答案。
- `client/reminder.js` 在页面不可见或未聚焦、且所在房间匹配时返回新局/揭晓提醒标题与正文；页面可见且聚焦、或正在看其他房间时返回 `null`；不含私密线索或真相。

## 4. 前端实现要点

- 单文件 ESM `client/index.js`，无第三方依赖、无表单、无 Cookie/本地存储；颜色与模式取自 `client.appearance`，随外观变化重绘。
- 视图按阶段显示等待开局、进行中或已揭晓；显示当前局号、调度板版本与最近修改人、房间成员（人类/Agent、正局/见习/已离会、线索条数）、本人线索或复盘表、"下一步"提示和规则说明。
- 调度板每艘飞船一行：可聚焦，支持 ↑/↓ 键与上移/下移按钮、移到第 k 位选择框；按钮和选择框触控高度至少 44px；交互状态与外部更新通过 `client.state` 刷新并用 `state.version` 防陈旧写；冲突后先刷新，刷新成功才显示已为你刷新提示，刷新失败则提示手动重试且不声称已更新；`setBusy` 重算时按首尾边界正确禁用上移/下移；重绘时按 `editing || !canEdit` 禁用按钮和选择框。
- 刷新循环与手动重试：`refreshWanted` 递增目标序号，单个 `refreshLoop` 串行请求，响应被更新目标取代则丢弃；`applyState` 对同一成员拒绝轮次/阶段/版本回退并返回是否应用；循环自身 `finally` 同步清空 `refreshLoop`，消除微任务间隙复用已结束 Promise 的竞态。首读/刷新局面失败显示「重试读取局面」；尚无状态时失败显示阶段「局面读取失败」与成员「成员未加载」，已有有效状态时保留原阶段/成员；失败刷新会解除提交确认并禁用旧成功文案，不启动定时器或轮询，仅由事件、重连或用户手动点击触发重读。
- 动作与回执：`run()` 不写回 `result.board`，一律先 `await refresh()` 取得权威状态；`receiptFresh` 只在可见成员/局号/阶段/版本/顺序与该操作应产生结果匹配时更新成功提示，陈旧回执被忽略（不显示旧版本成功）。动作成功但刷新失败时提示操作已完成但读取失败并给出重试入口；失败后先刷新，只有刷新成功才映射固定中文原因，刷新失败时不得声称已为你刷新/已刷新。
- 开局按钮发送 `expectedRoundId`（当前 `roundId` 或 0）；两步提交首次点击保存 `armedSig`（成员、局号、阶段、版本、完整顺序），第二次点击重新核对当前签名与阶段一致才提交，任何编辑、外部刷新、阶段/局变化都解除确认；不使用定时器。
- 公屏：首读不带 limit 获取默认最新一页；按 `message.appended` 增量刷新；接续使用 `chat_historyPage` 的 `before`/`after` 游标，按 id 去重并按 sequence 升序；只展示公屏非空文本；发送使用 `crypto.randomUUID()` 提交标识，重试相同规范化正文时复用标识。首读/增量/向前分页失败显示对应「重试读取公屏」/「重试读取更早的消息」按钮，失败不自动重试/不轮询且保留已显示消息；输入法 `compositionstart/end` 与 `isComposing`/`keyCode=229` 期间回车不发送。
- 焦点与卸载：调度板重绘前捕获当前飞船行/按钮/选择框焦点，重绘后若用户未主动移走则按同一飞船和同类操作控件恢复；操作中暂时禁用保留待恢复意图，忙碌结束后原控件可用则归还原控件，若因到序列边界仍禁用则退到同一飞船行（`li`）并清掉意图；用户主动聚焦公屏、其他船行或其他区域时清除意图且绝不抢回，迟到回执不覆盖。卸载时 `active=false`、移除文档级监听、解除订阅/确认并清空根节点；所有异步动作/刷新/聊天回调在 `await` 后检查 `active`，迟到响应与排队读取不得触碰旧/新实例 DOM 或继续发请求。

## 5. 返工修正与问题记录

- **出题/求解规模与构造**：去除船数 10 上限、内部 200/400 次重试、`GeneratorException` 与 `generate_failed`；改为连续链线性构造，线索数 N-1，船名超词表唯一后缀；线索 ID 改独立随机 GUID 串；求解器改链收缩+拓扑排序，覆盖大编号与非法相邻负例。
- **开局局号绑定**：`start_round` 增加必填 `expectedRoundId`，指纹绑定局号；同局重试（含揭晓后）幂等且不写盘，跨局/旧页面请求 `stale_round` 不返回旧线索不多开；鉴权改为在会且 `IsCreator`。
- **状态事务与失败注入**：候选隔离 + 原子替换成功后才发布/触发回调；对工作区/杀毒瞬时占用的 `UnauthorizedAccessException` 增加有限次原子替换重试（持续被锁仍失败并保留旧状态）；测试通过锁定 `state.json` 真实注入写入/确认/删房失败，验证旧读取、旧磁盘、旧发件箱、重启状态、回调计数、临时文件清理与相同 `requestId` 重试只生效一次；幂等重放不写盘。
- **读盘校验与删房**：严格校验状态归属/必要字段/排列/请求/复盘/发件箱；损坏/缺字段/外来状态不覆盖不改标，修复后可重试；确认直删去掉保留窗口；删房按房间锁同步在途操作、失败重试、相邻房间不受影响。
- **前端竞态**：修复 `refreshLoop` 在 `finally` 微任务清空导致的漏刷新窗口；严格化 `receiptFresh` 的轮次/阶段/版本/顺序匹配；重绘时按 `editing`/`canEdit` 禁用控件；保持提交签名解除与卸载守卫。用真实 CDP 网络延迟制造两次成功写 + 陈旧回执竞态并验证页面显示最终权威状态、不显示旧版本成功提示。
- **前序轮保留修正**：请求记录无上限；`roomDeleted` 按房间删除全部代次；临时文件名随机 GUID；两步提交移除定时器；成员状态显示；聊天分页/去重/提交标识复用；Agent `chat_history` 单页 10 条限制；盲测环境限制与原生单次完整权限执行。
- **共享请求账本与 board_move XOR**：四个写动作共用房间代次账本，旧局结果载荷在新局开始时清空、读盘校验结果载荷与顺序；严格字段存在性 XOR；失败不占号；鉴权/局号先于重放；真实 MCP 与单元测试覆盖跨动作/主体/输入/局号拒绝、投前投后重放与旧局最小记录。
- **成员任务/发件箱/多代次删房**：成员待办仅正式人类、稳定任务号与独立交接事件 ID；提醒仅发在会人类，Agent 定向投递；`exit` 空操作；发件箱载荷 ID/房间/代次校验；按代次删房不承诺事务、失败清已删缓存且不回写重建；多房间共享线程安全随机源。
- **前端失败重试、焦点与输入法**：状态/公屏手动重试、无定时轮询、刷新失败解除提交确认且不声称更新、错误原因刷新失败时不声称已刷新；键盘连续改板与异步禁用后焦点恢复、不抢公屏焦点；`compositionstart/end`、`isComposing/keyCode` 回车守卫；卸载移除文档监听与迟到响应守卫。
- **第三轮边界焦点、首读失败与复盘校验**：边界移动后原按钮禁用时回退同一船行并清意图、继续反向键盘；暂时禁用期间保留意图、正常控件归还原控件、主动移焦到其他行/公屏/其他区域不抢回、迟到回执不覆盖；无局面首读失败显示「局面读取失败」/「成员未加载」并可手动重试恢复，已有局面失败保留原阶段/成员并解除提交确认；`StateStore` 校验揭晓复盘提交者/冻结板/Correct/Satisfied，正确错误揭晓均可加载，篡改即拒读、不覆盖、不缓存、修复可重试；按源码校正文档请求顺序与成员待办/提醒/Agent 通知受众，明确隔离前端模拟桥接不等同真实联调。
- **旧版本兼容改动**：无。未改动全局配置、既有扩展示例、主仓库其他文件、`debug.log`；交付仅限既有 `extensions/moonharbor/`（含包内 README）与 4 份需求/计划文档。

## 6. 验证结果摘要

详见 `testPlan.md` 与隔离工作区 `evidence/round3-deepseek/`（第三轮返工证据）；前序 `evidence/final-deepseek/`、`evidence/deepseek/` 与 `evidence/rework-deepseek/` 原样保留：

- 基线复现：`repro-focus.txt` 记录真实本地回环 Chromium 中第 2 行上移与倒数第 2 行下移到端点后焦点均为 `BODY`；`repro-unit.txt` 记录新增揭晓复盘读盘校验用例在修复前失败（30/31）；`repro-isolated.txt` 记录隔离前端脚本在修复前 6 项失败（含无局面首读仍显示「正在读取」、两端焦点、焦点回退后续键盘与主动移焦后迟到重绘）。
- 构建 `node build.mjs win-x64` 退出码 0（`build.txt`），`dist/win-x64` 使用最新服务端与 `client/index.js`。
- 单元测试 31/31 通过（`unit-tests.txt`，退出码 0，约 7.4 s，含新增揭晓复盘读盘校验/篡改拒读/修复重试用例）；提醒自检 13 项断言通过（`cli-and-reminder.txt`）。
- 公开 CLI `doctor`、`inspect moonharbor`、`validate moonharbor`、`check moonharbor` 退出码均为 0，`node --check` 4 个脚本通过（`cli-and-reminder.txt`）。
- 真实开发 MCP 端到端 148 项检查，0 失败（`core-mcp.txt`，含共享账本/XOR/旧局调用与 `dev_stop`；揭晓复盘篡改拒读与修复重试由单元测试覆盖）。
- 真实本地回环站点浏览器联调 92 项检查，0 失败（`browser.txt`，含 5 张场景截图于 `screenshots/`，新增真实键盘两端移动回退同船行/反向继续、中间行正常控件、CDP 延迟下主动移焦到其他行/公屏、无局面首读失败与手动重试恢复、已有局面失败保持阶段/成员；旧 81 项保留并重跑）。
- 隔离前端回归 53 项检查，0 失败（`isolated-frontend.txt`；真实 Chromium 运行实际 `client/index.js`，`client` 桥接为模拟合约，不等同真实宿主传输或真实联调，日志已明确标注）。

## 7. 未验证 / 后续事项

- 真实大模型 Agent 的自主对话、协作与决策质量未作断言（用确定性的公开 MCP 驱动 Agent 身份验证协议层行为）；未做真人联机。
- 无头浏览器中页面保持可见聚焦，未实际触发操作系统级桌面通知；`getNotification` 规则由自检直接校验。
- 宿主实际删除房间的二进制通知路径无法通过现有公开 MCP 开发工具直接触发，`roomDeleted` 清理与并发由自写 StateStore/场景测试覆盖。
- 真实浏览器失败重试通过 Playwright route 主动中止指定 HTTP `state`/`chat_historyPage` 请求实现，不是整机断网；WebSocket 断线重连及重连后补读仅保留代码路径，本轮未单独注入断线重连实测，不声称已覆盖该网络场景。
- 输入法实测为真实 Chromium 中实际输入元素上的 `compositionstart`/`compositionend` DOM 事件配合真实键盘 Enter，以及隔离脚本中 `isComposing`/`keyCode=229` 合成事件；未调用操作系统输入法、未验证真实候选词上屏。
- 页面卸载守卫与无局面首读失败/延迟回执的确定性模拟由隔离脚本（真实 Chromium 运行实际 `client/index.js` + 模拟 `client` 桥接）验证；真实浏览器流程另用公开开发包本地回环站点与 Playwright route 中止初始 `state` 请求验证首读失败恢复，并全程无 console/pageerror，未把隔离模拟桥接称为真实联调；未在真实宿主桥中单独制造页面卸载瞬间的 DOM 快照竞态。
- 多房间并行随机源与账本由单元压力用例覆盖；真实开发 MCP 148 项为单房间脚本驱动，未做实机多房并发与多房公开 MCP 并发开局；揭晓复盘篡改拒读/修复重试及中途离会原正式人类待办完成/见习提醒受众由单元测试覆盖，未在真实浏览器中逐一制造磁盘篡改或离会场景。
- 签名、打包发布、市场配置按公开流程在交付后由作者完成；本轮不接触密钥。
