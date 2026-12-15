# 月港调度室 设计

需求见 `docs/需求分析/月港调度室.md`。本文只写与需求对应的设计与取舍，实现步骤见同目录 `impl.md`，用例见 `testPlan.md`。工程目录 `extensions/moonharbor/`，场景 ID `moonharbor`。

## 1. 核心概念

| 概念 | 定义 |
| --- | --- |
| 局（Round） | 一次完整的出题、讨论、提交与揭晓。局号从 1 递增，所有修改与提交都携带局号，用于隔离旧局操作。 |
| 阶段（Phase） | `lobby`：尚无局或上一局已揭晓且尚未开新局；`playing`：进行中；`revealed`：已揭晓。阶段由当前局推导，不单独存储，避免不一致。 |
| 飞船（Ship） | 一局中的靠港飞船，有稳定 id 与中文名。所有人看到的"损坏日志"顺序（`ships` 列表顺序）相同。 |
| 真相（Truth） | 飞船的真实靠港顺序，仅存于服务端状态，只在本局揭晓后的复盘中公布。 |
| 线索（Clue） | 关于两艘船的私密证据。三种句式：紧跟、早于、晚于。每条线索恰有一位持有人。 |
| 调度板（Board） | 全队共享的靠港序列提案，带版本号与最近修改人。初始内容是损坏日志顺序。 |
| 正局成员 | 开局时在会的成员，持有本局线索，可提交。 |
| 见习成员 | 开局后才加入的成员，本局无线索、不可提交，可看板、讨论、改板。 |
| 场景代次（Generation） | 宿主分配的代次标识。所有状态按（房间，代次）隔离，切换场景再切回会得到新的代次和干净的等待开局状态。 |

## 2. 谜题引擎

### 2.1 约束规范化

- 紧跟 `甲紧跟乙`：`pos[甲] = pos[乙] + 1`，记为 `Adjacent(甲, 乙)`。
- 早于 `甲比乙早`：`pos[甲] < pos[乙]`，记为 `Before(甲, 乙)`。
- 晚于 `甲比乙晚`：与"乙比甲早"同一约束，规范化为 `Before(乙, 甲)`，只保留句式差异。

### 2.2 求解器

`Solver` 把排列约束化为"紧跟链 + 链间 DAG"，不再枚举排列或使用 32 位位掩码：

- `Adjacent(x, y)` 的语义固定为 `x` 紧跟 `y`（`x` 位于 `y` 后一位），据此构造 `next[y]=x`、`prev[x]=y` 的连续链。先检查编号越界、自相邻、未知约束类型、同一船有冲突后继/前驱、以及紧跟成环；任一违反直接 `Unsat`。重复的同一相邻约束幂等接受。
- `Before(x, y)` 映射到链：若两条船在同一链内，要求 `index(x) < index(y)`，否则 `Unsat`；跨链则加有向边 `chain(x) -> chain(y)`（重复边去重）。
- `Classify(n, constraints)` 对链 DAG 做 Kahn 拓扑排序：存在有向环或无法处理全部链则 `Unsat`；拓扑过程中任意一步同时出现多个零入度链，则存在至少两种合法靠港顺序，返回 `Multiple`；恰好每一步唯一零入度链则返回 `Unique`。时间复杂度为 O(船数 + 约束数)，空间线性，支持任意大的飞船编号（测试覆盖 33/58/103 船）。
- `CountSolutions(n, constraints, limit)` 在 `limit <= 2` 时直接用 `Classify` 得出 0/1/至少 2（`Multiple` 返回 `limit`）；更大 `limit` 委托 `FindSolutions`。
- `FindSolutions(n, constraints, limit)` 只在链 DAG 的拓扑序上做有界 DFS，找到 `limit` 个即停止，再把选中的链展开为船编号序列；不按单船位置枚举，也不做阶乘级全排列。生成器只要求判定唯一性，不调用大上限枚举。
- 示例题（白鲸紧跟飞燕、北斗早于白鲸、星火晚于飞燕）的验证用例以及小规模暴力枚举交叉验证保留在测试工程；非法相邻、矛盾链、自相邻、越界、环与链内反向先后均有专门负例。

### 2.3 生成器

输入：成员数 M（≥1），随机源。输出：飞船名、乱序、真相、带持有人的线索（`GeneratedPuzzle` 不再含失败尝试次数）。

1. 飞船数 N = M + 3，无人数/船数上限（`ShipCountFor(M) = M + 3`）。基础词表 20 个名字，超出后追加 `·k` 编号，保证任意 N 下名字唯一。
2. 随机生成真相排列，并随机取 N 个唯一船名。
3. 随机取 `chainCount ∈ [2, N-1]`，从 N-1 个位置间隔中随机选 `chainCount-1` 个切点，把真相切成若干非空连续链。
4. 链内每条相邻边加一条 `ImmediatelyAfter` 线索（后船紧跟先船）；相邻两条链各随机选一艘代表船，加一条 `Before` 或镜像的 `After` 线索。线索总数为链内边数 + 链间边数 = (N - chainCount) + (chainCount - 1) = N - 1 = M + 2，与人数线性同阶。
5. 随机打乱线索顺序，再按 `i % M` 轮流分配持有者：每人至少一条；M ≥ 2 时每人至多两条（M=1 时唯一成员持有全部 3 条）。
6. 构造正确性：链内紧邻把每条链的顺序完全固定，相邻链代表船的有向边把"链"排成一条唯一 DAG 链，因此合并后唯一解；删除任意一条线索会断开链内相邻或相邻链连接，使解数至少为 2，所以任意真子集都不唯一。M ≥ 2 时每位成员自己的线索数（≤2）严格少于全部线索数（M+2），是全部线索的真子集，故单人子集必不唯一。
7. 生成后用 `Solver.Classify` 复核合并唯一，并在 M≥2 时复核每位成员子集为多解；仅作为内部不变量保护，失败抛 `InvalidOperationException`，不做随机重排/换真相的重试，也没有 `GeneratorException` 或 `generate_failed` 业务分支。
8. 乱序：随机排列且通过交换前两艘保证不等于真相。每条线索 ID 用 `Guid.NewGuid().ToString("N")` 独立随机生成，与真相、链划分、分配顺序无关，不暴露序号。
9. 随机性只影响真相、切点、代表船、句式、线索顺序/持有者与 ID，不改变上述线性规模与可解性保证；测试覆盖 1、2、7、30、55、100 人（200 局小规模与多组大规模）。

### 2.4 验题与保密边界

- 开局前生成器内复核合并线索唯一解与单人子集不唯一，验证失败视为内部错误不开局；不再存在随机重试或生成失败降级路径。
- 进行中的投影不含真相、不含量化线索是否满足、不含他人线索。
- 线索文本在生成时固定写入状态，避免重算漂移。

## 3. 状态模型

服务端按（房间，代次）保存一份 `RoomState`，JSON 文件落在插件根目录 `data/rooms/<房间>/<代次>/state.json`，原子写入（临时文件后替换）。

```
RoomState
  Room, Generation, Entered
  RoundCounter            最近一次局号
  Round: RoundState?      当前局（null 表示从未开局）
  Requests                本房间本代次所有写入动作共用的请求账本（requestId → 操作者、动作、业务输入指纹、所属局号、当前局结果 JSON）
  RequestOrder            请求账本插入顺序（无上限）
  GuidedJoins             已投递入场指引的（成员, 离场代次）
  Outbox                  发件箱记录：定向事件与网页事件；确认成功后直接移除，不含确认标记

RoundState
  Id, Phase(playing|revealed), StartedAt
  MemberTasks             本局正局人类成员 → 稳定成员任务编号（Guid 键值；Agent/见习不登记）
  Ships[]                 { Id, Name }，按损坏日志顺序
  Scrambled[]             损坏日志顺序（飞船 id）
  Truth[]                 真实顺序（仅服务端）
  Clues[]                 { Id, Kind, A, B, Text, Holder, HolderName }
  Board                   { Order[], Version, LastEditorId, LastEditorName, LastEditAt }
  Members[]               开局时的正局成员 { ParticipantId, DisplayName, Type, ClueCount }
  Submission?             { By, ByName, Order[], Correct, Checks[], At }
```

请求记录字段（`RequestRecord`）：操作者 `Actor`、动作 `Action`、业务输入指纹 `Fingerprint`（包含局号/预期版本/完整输入，避免跨局同输入碰撞）、所属 `RoundId`、原结果 `ResultJson` 与时间 `At`。同一房间、同一场景代次的 `start_round`、`board_set`、`board_move`、`submit` 共用这一份账本；同一局、同一操作者、同一动作、同一业务输入的重试按 `ResultJson` 返回原结果且不写盘。只在成功写入候选状态时记入账本，失败的请求不占号。开始新局时把旧局所有请求记录的 `ResultJson` 置空，仅保留操作者、动作、指纹与所属局号作为最小历史判别信息，不再持久化旧局私密线索快照；当前局请求的完整结果保留至下一局开始（不设人为条数上限）。

离场、重入、中途加入不从通知推导成员关系：投影时实时读取宿主提供的成员列表，正局身份由 `Round.Members` 决定，见习身份由"在会且不在 Round.Members"决定。因此重复投递的加入/离开通知不会造成状态错误。

`Requests` 与 `RequestOrder` 不设条数上限，也不逐出旧记录：当前局同一请求标识始终能按原结果幂等重放，或按 `request_reused` 拒绝；跨局后旧记录虽已清空结果载荷，仍保留最小判别信息——旧局原请求仍按 `stale_round` 拒绝，不返回旧局私密线索；把旧请求号改填新局号、换动作/操作者/输入则按 `request_reused` 拒绝。新局替换整个 `Round`；读盘校验要求当前局记录有合法原结果、旧局记录不含结果载荷、顺序与键一致且 `roundId` 不超过 `RoundCounter`。`PendingSinceNotify` 是仅内存字段（`[JsonIgnore]`），落盘不保存，用原子交换消费。

## 4. 模块与依赖

```
extensions/moonharbor/
  extension.json            清单：client.entry、server.entry、reminder.entry
  build.mjs                 脚手架原样
  Directory.Build.props     脚手架原样（本地 sdk 还原）
  sdk/                      随包 SDK（原样）
  client/index.js           月港调度台页面（单文件 ESM，具名导出 mount）
  client/reminder.js        提醒规则（导出 getNotification）
  server/Moonharbor.csproj  net10.0，引用 RoundTableMeeting.Scene.Sdk [0.1.0]
  server/MoonharborScene.cs ISceneExtension + ISceneWebEventSource + ISceneChatDeliveryRule
  server/Projection.cs      按操作者投影
  server/Puzzle/*.cs        ClueKind、Solver、Generator、ShipNames
  server/State/*.cs         RoomState、RoundState、OutboxRecord、StateStore
  server/JsonUtil.cs        统一 camelCase JSON 选项与输入读取
  tests/Moonharbor.Tests/   自写控制台测试工程（无第三方依赖）
  tests/reminder-check.mjs  提醒规则自检（Node 内置断言）
  README.md
```

依赖只有随包 SDK，不引入第三方包；测试工程用自写断言，不依赖测试框架包。

## 5. 场景动作

人类网页用 `client.action` 调用同名场景动作，Agent 用 `scene_call`/`dev_call`，工具名与参数对两类身份一致。

| 动作 | 输入 | 权限 | 效果 |
| --- | --- | --- | --- |
| `state` | 无 | 在会成员 | 返回当前投影（见第 7 节）。只读，不写状态。 |
| `start_round` | `expectedRoundId, requestId` | 在会且宿主确认的房主，且无进行中的局 | 先校验成员身份与所见局号（首次 0，否则上一局 `roundId`），再生成新局、分配线索、登记待办与提醒；同局重试幂等，跨局/延迟旧请求 `stale_round`。 |
| `board_set` | `roundId, expectedVersion, order[], requestId` | 在会成员 | 整体替换调度板顺序，版本 +1。 |
| `board_move` | `roundId, expectedVersion, shipId, direction(up/down) 或 toPosition(从 1 起), requestId` | 在会成员 | 移动一艘飞船，版本 +1。 |
| `submit` | `roundId, expectedVersion, requestId` | 本局正局成员 | 冻结调度板并揭晓，写复盘。 |

- `start_round` 必须传整数 `expectedRoundId`（≥0）与 UUID `requestId`。房主鉴权先于参数与重放：只有 `context.IsCreator` 且当前成员列表中存在且 `MembershipState == Joined` 的操作者可以通过，否则 `not_creator`（即使旧请求已存在或宿主仍标记创建者但已离会）。指纹为 `start_round:{expectedRoundId}`；同一局内重试同 `requestId`+同操作者/动作/指纹返回原结果且不写盘；不同操作者/动作/指纹复用 `request_reused`。记录存在但记录里的 `roundId` 不是当前局 → `stale_round`；新请求的 `expectedRoundId` 不等于当前局号（无局为 0）→ `stale_round`；与当前局号相同但局仍在进行 → `round_in_progress`。因此跨局旧开局请求或旧页面延迟请求既不会返回旧局私密线索，也不会多开一局。
- `requestId` 必须是 UUID；所有写入动作共用请求账本，指纹包含动作、局号、预期版本与完整业务输入（`board_set` 顺序、`board_move` 船只与方向/目标位），同一 `requestId` 用于不同动作、不同输入、不同操作者或改填新局号均被拒绝 `request_reused`。权限与局号在重放前核对：`start_round` 先校验房主；`board_set`/`board_move`/`submit` 先经 `RequireCurrentRound` 校验必填输入局号与在会成员身份（`submit` 还先解析 `requestId`，并在重放前拒绝见习提交）。因此非在会成员、见习提交、错误/旧局号的权限与局号拒绝优先于账本重放；以旧局号调用旧局原请求仍返回 `stale_round`。
- `board_set`/`board_move` 的核对与重放顺序：先读取必填 `roundId` 并执行 `RequireCurrentRound`（无局 `no_round`、非当前局 `stale_round`、操作者不在当前成员列表或非 `Joined` 为 `not_member`）；再读取 UUID `requestId` 与整数 `expectedVersion`，校验动作参数并构造参数指纹。`board_set` 指纹为 `board_set:{roundId}:{expectedVersion}:{order 逗号拼接}`；`board_move` 的 `direction` 与 `toPosition` 按字段存在性必须且只能传一个（显式 `null` 也算已传，随后按类型校验拒绝），同传或都不传均 `invalid_input`，`direction` 只能为 `up`/`down`，`toPosition` 须为整数，指纹分别为 `board_move:{roundId}:{expectedVersion}:{shipId}:{direction}` 或 `board_move:{roundId}:{expectedVersion}:{shipId}:to{toPosition}`。随后若 `requestId` 已在共享账本中：先按操作者/动作/指纹校验（不一致 `request_reused`），再核对记录局号与当前局号（不一致 `stale_round`），通过后原样返回记录结果（不检查当前版本/阶段/移动边界，不写盘）；仅对新请求依次校验 `expectedVersion`（`board_conflict`）、进行中阶段（`round_over`）、移动边界/目标位（`invalid_input`）或调度板排列（`invalid_order`），通过后版本 +1。
- `expectedVersion` 必须等于当前版本；提交也带版本，保证成员提交的是自己看到的调度板。
- 只有状态真正改变（非幂等重放、非重复通知）时才落盘，并在落盘提交后调用 `MarkStateChanged()`、通知 `OutboxChanged`；`moonharbor.changed` 网页事件在成功提交前写入候选发件箱，随状态一起原子落盘。

## 6. 错误码

所有业务拒绝以 `ArgumentException("code: 成员可见原因")` 抛出，宿主把 `code: 原因` 交给调用方；`dev_replay` 的 `expectRejection` 按码匹配。

| 码 | 场景 |
| --- | --- |
| `not_creator` | 非房主、已离会房主或无成员记录者开始新局 |
| `round_in_progress` | 进行中按当前局号再次开局 |
| `stale_round` | 局号/代次与当前局不一致，或 `start_round` 基于旧局/旧页面 |
| `no_members` | 开局时没有在会成员 |
| `no_round` | 尚未开局就改板或提交 |
| `round_over` | 已揭晓后改板或提交 |
| `observer` | 见习成员提交 |
| `not_member` | 已离场成员操作 |
| `board_conflict` | 版本不一致，原因中附最新版本与修改人 |
| `invalid_order` | 顺序不是全部飞船的排列 |
| `invalid_input` | 缺字段、类型错误、requestId 非 UUID |
| `request_reused` | 同一 requestId 用于不同请求 |
| `unknown_action` | 未知动作 |

错误文本只描述公开信息，不含线索或真相。

## 7. 投影

`state` 返回：`you`（身份、角色、权限位）、`phase`、`roundId`、`ships`（损坏日志顺序）、`board`、`members`（在会状态、角色、线索条数）、`clues`（仅本人；等待开局为空）、`review`（仅揭晓后）、`next`（按阶段与角色的下一步提示）。揭晓后 `review` 包含提交序列、真实顺序与逐条核对（线索原句、持有人、是否满足），这是有意公开。

`start_round`、`board_set`、`board_move`、`submit` 返回各自结果的子集：新局摘要（含本人线索）、新版本调度板、复盘。

## 8. 并发、幂等与隔离

- **按房间同步**：`StateStore` 用 `ConcurrentDictionary<room, RoomBucket>` 保存每房间的永久锁对象与各代次缓存；同一房间的读写、确认、删房和所有代次共享该锁，锁对象不随删房丢弃，避免旧句柄另起新锁。不同房间互不阻塞。
- **隔离候选与提交顺序**：`WithLock` 在锁内读取/加载当前状态；写入时先深拷贝 JSON 成候选，在候选上完成版本校验、业务修改、请求记录与发件箱；只有 `Save` 原子替换成功后才把候选发布到内存缓存。保存或业务抛异常时缓存与磁盘均保持旧状态。`commitWhen` 允许幂等重放与重复通知跳过落盘，不触发内存发布。
- **落盘失败可重试**：同目录临时文件带随机 GUID 后缀，写完后原子替换目标；对操作系统/杀毒短时占用导致的 `IOException`/`UnauthorizedAccessException` 做有限次重试（持续被锁仍抛出并保留旧文件），临时文件清理也在 finally 中尽力完成。失败不会留下候选、请求记录、新发件箱、`MarkStateChanged` 或 `OutboxChanged`；原请求用相同 `requestId` 重试只生效一次。
- **读盘校验与失败重试**：`Load` 先解析 JSON，再校验必需字段齐全、序列化房间/代次与请求键完全一致、轮次/阶段/飞船/成员/线索/调度板/请求/复盘的结构与排列一致（船数=成员数+3、线索数=成员数+2、发件箱载荷可反序列化且 ID 一致等）；已揭晓复盘还须校验提交者属于本局正式成员、提交序列与冻结的调度板一致、`Correct` 与提交序列是否等于真相一致、每条 `Satisfied` 用提交序列按与提交时相同的 `Solver.Satisfied` 语义重算。正确与错误答案的揭晓状态均可合法加载；单独篡改提交者、冻结板/提交序列、`Correct` 或任一 `Satisfied` 时拒绝加载，不覆盖原文件、不缓存坏状态，修复文件后同一实例可重试加载成功。损坏、缺字段或外来房间/代次文件抛 `InvalidDataException`，不写回、不改标、不缓存空状态；修复磁盘文件后同一实例可重试加载成功。批量 `EnsureAllLoaded` 只有完整扫描成功后才置位，失败后下次可重试。
- **通知后置**：`PendingSinceNotify` 随候选复制并在发件箱入队时递增；只有提交成功后 `TakePendingNotify` 才消费已发布状态的标志并触发 `OutboxChanged`。`Pending`/`PendingWebEvents` 读取已发布缓存中的发件箱记录。
- **确认直删**：`Acknowledge` 扫描已加载状态的发件箱，命中后克隆、删除该记录、原子落盘成功后才替换缓存；没有 `Acknowledged` 字段、没有 Retention 定时清理，重启后已确认记录不会复活。失败保留原记录可重试。
- **删房**：`DeleteRoom(room)` 获取该房间锁，按代次目录逐个删除（不引入昂贵的目录事务，也不承诺整房原子回滚）并同步移除已删代次的缓存，最后删除房间目录并清空缓存；中途失败时保留仍存在磁盘上的代次缓存并清除已删代次的缓存，重试继续删除剩余目录。访问已删代次会按新等待开局处理，残留缓存或确认写回不得重建已删代次；与同房间在途写入/读取/确认严格串行，精确 GUID 目录不会波及相邻房间。
- **发件箱载荷校验**：`Load` 除已有结构外必须校验每条 delivery/web 载荷的 ID、房间、代次与记录及状态一致；不匹配抛 `InvalidDataException`，不改写原文件、不交给宿主；`Pending` 反序列化时再次核对。
- **多房间随机源**：场景实例不共享非线程安全 `Random` 字段，生成器调用使用线程安全的 `Random.Shared`（或等价线程安全方案），避免不同房间并行开局竞态。
- 场景代次是状态键的一部分；旧代次的状态保留在磁盘但不再被读取；`roomDeleted` 通知按房间删除目录下全部代次的状态与缓存（宿主删除房间时通知代次为全零 GUID）。

## 9. 持久化与生命周期

- `Initialize(root)`：数据目录为 `<root>/data`，与 `server`、`client` 分开。
- `Notify`：`enter` 首次创建状态并给在场的 Agent 投递入场指引；`exit` 是空操作（不改变任何业务状态）；`memberJoined` 给 Agent 按（成员，离场代次）只投递一次指引；`memberLeft`、`agent.activity` 无副作用；`roomDeleted` 按房间删除全部代次状态。所有通知幂等，重复通知不重写磁盘，写入失败不发布候选、可重试且不重复投递。
- `Dispose` 释放资源；文件只在写入时打开。
- 发件箱与状态同一文件落盘，临时文件名带随机后缀后原子替换，成功后才触发 `OutboxChanged`；`Pending`/`PendingWebEvents` 返回未确认记录，`Acknowledge` 直接从落盘发件箱移除对应记录，不保留确认时间或保留窗口；重启后宿主重新读取即可继续投递。请求记录不设人为上限并随状态落盘。

## 10. 面向 Agent 与人类的下一步提示

- Agent：工具说明写明每个动作的含义、参数和保密边界；新局开始、调度板被他人修改、揭晓、公屏发言时投递中性提醒（`SceneDelivery`，用途 Notification），文本只说明发生了什么和可读取的操作，不含任何人的线索或答案，不规定 Agent 说什么。
- 公屏路由（`ISceneChatDeliveryRule`）：自由讨论时公屏消息通知所有在会 Agent（点名时不允许跳过）；非自由讨论时只通知被点名的 Agent；私聊只通知作为收件人的 Agent；发送者自己不收。
- 人类：页面按阶段与角色显示"下一步"。成员待办（`roundtable.member-task`）在开局时为本局全体正式人类成员（开局在会的人类；Agent 与中途加入见习不登记）登记，按成员保存独立稳定任务号；揭晓完成时为本局开局登记的全体正式人类逐一完成，包括中途已离会的原正式人类，登记与完成使用同一任务号、两个交接事件 ID 各自独立，跨重启保持身份。提醒事件（`roundtable.reminder`）在开局时发给开局在会的人类、在揭晓时发给揭晓时仍在会的人类（含中途加入的见习，不含已离会者），由 `client/reminder.js` 决定在页面未显示时提示。Agent 不作为成员待办或提醒受众，继续接收当前在会期间的定向 `SceneDelivery` 指引（开局/改板/揭晓/公聊），不含线索或真相。

## 11. 前端

单文件 `client/index.js`，具名导出 `mount(root, client)`，无第三方依赖，不依赖表单提交、Cookie、本地存储；请求标识用 `crypto.randomUUID()`。

- 布局：标题与局号/阶段、"下一步"提示、房间成员（角色、线索条数）、靠港序列调度板、我的线索（揭晓后为复盘）、公屏讨论、操作区（开始新局 / 两步确认提交）、规则说明。
- 调度板：每艘飞船一行，显示位置序号与船名，提供"上移""下移"按钮与"移到第 k 位"选择框；行本身可聚焦，↑/↓ 键移动；按钮高度不小于 44px；所有修改带当前版本号，冲突后重新读取：刷新成功才提示固定文字"调度板已被其他人更新，已为你刷新。请确认后再调整。"，刷新失败不得声称已刷新并提示手动重试（服务端异常原因另含最新版本与修改人）。提交确认绑定确认时的可见签名（成员 ID、局号、阶段、调度板版本、完整顺序），任何编辑、外部调度板更新、阶段/局变化或刷新失败都会解除确认，不设时间限制。
- 开始新局按钮发送当前可见 `roundId` 推导的 `expectedRoundId`（等待开局 0，否则为该 `roundId`）。提交/改板/开始动作进行中以及揭晓后所有控件正确禁用（选择框和按钮在重绘时也读取 `editing`/`canEdit`，避免外部刷新重绘后短暂可点）。
- 刷新与手动重试：`refresh()` 用递增目标序号串行执行，同一时刻只有一个读取循环；旧请求响应若已被更新请求取代则丢弃，不覆盖；只接受同一成员且轮次/阶段/版本不回退的状态。`refreshLoop` 在循环自身 `finally` 中同步清空，避免微任务间隙复用已结束 Promise 漏取最新状态。首次/刷新局面失败时显示「重试读取局面」按钮；尚无有效局面时阶段显示「局面读取失败」、成员显示「成员未加载」，不残留「正在读取」，手动重试成功后恢复权威阶段与成员；已有有效局面时刷新失败保留原阶段与成员，不把旧局面清空。公屏首读/增量/向前分页失败时显示对应的「重试读取公屏」/「重试读取更早的消息」按钮；无定时轮询，只由事件、重连或用户点击触发重读。刷新失败不得声称已刷新，并解除已进入的提交确认。
- 动作回执：`run()` 绝不把 `result.board` 写回 `state.board`，而是等待权威 `refresh()` 完成；只有 `receiptFresh` 验证可见状态仍处于该动作应产生的轮次/阶段/版本/顺序（`start_round` 校验 `expectedRoundId+1`、可见轮次/playing/版本/顺序；改板校验同轮次/playing/同版本/顺序且版本大于预期；提交校验同轮次/revealed/复盘轮次）且刷新成功时才显示成功提示，否则保持当前权威界面不显示旧成功；刷新失败时错误原因也不得包含“已为你刷新/已刷新”。失败后先刷新再显示固定中文原因。
- 焦点与输入法：调度板重绘前记录当前飞船行/同类控件（按钮/选择框）的焦点，重绘后在未被用户主动移走时恢复同一飞船的同类控件；操作进行中控件暂时禁用时保留待恢复意图，忙碌结束后原控件可用则归还原控件，若原控件因到序列边界仍禁用则退到同一艘飞船行（`li`）并清掉意图；用户主动把焦点移到公屏、其他船行或其他区域时清除待恢复意图，迟到回执、重绘或刷新不得抢回焦点或覆盖输入内容。输入框回车发送须忽略 `isComposing` 的输入法合成回车。
- 卸载：清理订阅、解除确认、清空根节点并置 `active=false`；所有异步动作/刷新/聊天回调在 `await` 后检查 `active`，不再操作 DOM、不再发新请求。
- 线索：只渲染服务端返回给本人的线索；揭晓后渲染逐条核对表。
- 讨论：首读不带 limit 得到宿主默认最新一页（100 条），点"读取更早的消息"用 before 向前翻页，收到 message.appended 或重连后用 after 补读；按 id 去重、按 sequence 升序，只显示公屏非空文字，游标仍取原始页首尾 id；按钮或回车发送、输入法组词不发送、读取与发送状态分开、宿主错误不直出。
- 外观：颜色取自 `client.appearance`，随外观变化更新；窄屏单列。

## 12. 安全与保密

- 身份、房主、成员关系均来自宿主核实的 `SceneContext`；页面权限位只是显示控制。
- 真相只在揭晓后进入投影；他人线索从不进入投影；错误、事件、提醒均不含私密信息。
- 前端包内不含任何题库或答案；题目在服务端运行时生成。

## 13. 可测试性

- 求解器、生成器、状态机、持久化均为纯 C# 类，可用构造的 `SceneContext` 与指向临时目录的 `StateStore` 直接驱动，无需宿主；通过锁住状态文件可真实注入写入/替换/确认/删房失败，验证事务回滚、可重试与不复活。
- 场景动作同名供网页与 Agent 使用，真实站点上可用开发 MCP 的 `dev_call`、`dev_replay(expectRejection)` 驱动并断言。
- 页面挂载状态可从 `html[data-scene-state]` 读取，便于浏览器自动化等待。

## 14. 实现确认

- `reminder.entry` 清单键名经 `dev_validate` 实测可用；`client/reminder.js` 的规则由 `tests/reminder-check.mjs` 直接驱动校验。
- 真实站点验证了 `MarkStateChanged()`、广播 `moonharbor.changed` 网页事件与 `client.onMembersChanged` 并用后，人类页面无需刷新即可同步新局、调度板、成员状态和揭晓；不依赖宿主内部通知范围。
- `dev_call` 只向测试脚本暴露业务拒绝码；完整原因文本由服务端异常携带（单元测试校验关键信息），网页显示固定中文提示。
- 第一轮返工验收在隔离工作区 `evidence/rework-deepseek/` 留证（单元测试 25/25、真实开发 MCP 130/130、真实浏览器 61/61），第二轮返工在 `evidence/final-deepseek/` 留证（单元测试 30/30、真实开发 MCP 148/148、真实浏览器 81/81、隔离前端 39/39），第三轮返工在 `evidence/round3-deepseek/` 留证（单元测试 31/31、真实开发 MCP 148/148、真实本地回环站点浏览器 92/92、隔离前端回归 53/53；另有基线复现 `repro-focus.txt`、`repro-unit.txt`、`repro-isolated.txt`）；旧证据保持不变。隔离前端回归是真实 Chromium 运行实际 `client/index.js`、`client` 桥接为模拟合约，不等同真实宿主传输或真实联调；真实 MCP 与真实浏览器均走公开开发包本地回环站点，链路边界见测试计划。最终数量与边界以 `testPlan.md` 与 `impl.md` 实测记录为准。
- 旧版本兼容性变更：无。未引入旧状态格式迁移、兼容开关或宿主/开发包内部依赖。
