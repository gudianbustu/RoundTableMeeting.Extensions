# 需求 104 测试计划与执行记录：月港调度室

- 被测扩展：`extensions/moonharbor/`（id `moonharbor`，版本 `0.1.0`）
- 需求：`docs/需求分析/月港调度室.md`
- 设计：`docs/plans/006-月港调度室/design.md`
- 实施记录：`docs/plans/006-月港调度室/impl.md`

## 1. 测试环境与方法

- Windows win-x64；Node.js v24.24.0；.NET SDK 10.0.405（隔离工作区 `global.json` 固定；交付包不附带 `global.json`，服务端只从包内 `sdk/` 离线还原 `RoundTableMeeting.Scene.Sdk 0.1.0`）。
- 公开开发包 `@roundtablemeeting/dev@0.1.0` 与 `@roundtablemeeting/dev-win-x64@0.1.0` 由本地 `.tgz` 离线安装。
- 盲测边界：只使用公开开发包 README、公开 SDK 类型说明、公开示例与公开 CLI/MCP 输出；没有读取主仓库源码、其他插件、旧盲测材料或开发工具内部实现；没有使用 `NODE_OPTIONS`、路径垫片、注入、伪造文件系统/结果。
- 浏览器联调用 Python Playwright 启动无头 Chromium 独立上下文，通过公开 `dev_open` 返回的一次性 `roomUrl` 进入真实本地回环站点 iframe，通过 DOM/按钮/键盘/输入框交互；用 Chromium CDP 网络延迟制造真实竞态时序，并用 Playwright `page.route` 主动中止指定 `state`/`chat_historyPage` HTTP 请求实测失败重试与无轮询；不伪造任何响应内容、不替换客户端代码。
- 本轮第三轮返工证据目录：`E:/Project/GDB/RoundTableMeeting.Extensions/.local/moonharbor-104/evidence/round3-deepseek/`（不随扩展提交）；前序 `evidence/final-deepseek/`、`evidence/deepseek/` 与 `evidence/rework-deepseek/` 原样保留。本轮新增/更新验证脚本为 `verify/repro_round3_focus.py`、`verify/run_round3_native.ps1`、`verify/e2e_core_round3.py`、`verify/e2e_browser_round3.py`、`verify/isolated_frontend_round3.py`；其中隔离前端回归是真实 Chromium 运行实际 `client/index.js`，但 `client` 桥接为模拟合约，不等同真实宿主传输或真实联调。真实站点 MCP/浏览器脚本使用公开开发包本地回环站点与 Playwright/CDP，日志访问令牌已脱敏，未读取/改动 `debug.log`。
- 原生验证命令因 DSH 文件沙箱对 Node/Playwright 模块解析与本地回环子进程的拒绝，以及 dotnet 在 `.local` 工作区写状态文件时偶发 `UnauthorizedAccessException`，按需单次提升到原生完整权限执行；未使用环境注入绕过。状态存储已对操作系统/杀毒瞬时占用增加有限原子替换重试，同时通过持续锁文件仍能注入真实失败并验证事务回滚。每次均正常关闭临时站点（`dev_stop`）与浏览器上下文。

## 2. 自动化验收结果

| 验证层 | 命令/入口 | 结果 | 证据 |
| --- | --- | --- | --- |
| 基线复现（修复前） | `python verify/repro_round3_focus.py`；修复前 `dotnet run ... -- <工作区临时目录>`；修复前 `python verify/isolated_frontend_round3.py` | 真实浏览器第 2 行上移/倒数第 2 行下移到端点后焦点均为 `BODY`（2 项均为 False）；单元 30/31（揭晓校验用例失败）；隔离前端基线（新增 G4b 前）52 项中 46 通过、6 失败 | `repro-focus.txt`、`repro-unit.txt`、`repro-isolated.txt`、`repro-focus.png` |
| C# 单元测试（求解器、生成器、共享请求账本、场景任务、揭晓复盘读盘校验、StateStore 故障/载荷/多代次删房/确认、持久化、路由、投影） | `dotnet run --project tests/Moonharbor.Tests/Moonharbor.Tests.csproj -c Release -- <工作区临时目录>` | 31/31 通过（退出码 0，约 7.4 s） | `unit-tests.txt` |
| 提醒规则自检 | `node tests/reminder-check.mjs` | 13 项 Node 断言通过 | `cli-and-reminder.txt` |
| 公开开发 CLI 静态/成品检查 | `node build.mjs win-x64`；`doctor`、`inspect moonharbor`、`validate moonharbor`、`check moonharbor`；`node --check` | 构建退出码 0；CLI 均退出码 0、无 issues；清单识别 reminder/client/server 与 win-x64 成品；4 个脚本语法通过 | `build.txt`、`cli-and-reminder.txt` |
| 真实开发 MCP（协议层、场景动作、共享账本、开局契约、幂等、并发、持久化、代次切换） | `python verify/e2e_core_round3.py` | 148/148 通过，0 失败（含 `dev_stop`） | `core-mcp.txt` |
| 真实本地回环站点浏览器联调（含失败重试、键盘边界焦点、DOM 组合事件回车） | `python verify/e2e_browser_round3.py` | 92/92 通过，0 失败（含 5 张截图） | `browser.txt`、`screenshots/` |
| 隔离前端回归（真实 Chromium 运行实际 `client/index.js`，模拟 `client` 桥接） | `python verify/isolated_frontend_round3.py` | 53/53 通过，0 失败；明确不等同真实宿主传输或真实联调 | `isolated-frontend.txt` |

### 2.1 单元测试覆盖（31 项）

- Solver（4 项）：示例题唯一解；不完整线索多解且 Satisfied/计数一致；n=4..7 小规模与暴力枚举逐项一致；非法相邻（自相邻、越界、相互紧跟、冲突后继/前驱、未知/矛盾）、链内正向相容/反向矛盾、有向环、33/58/103 船全链与闭环负例，以及无条件/大编号 `CountSolutions(limit=2)`/`FindSolutions(2)` 线性结束（不依赖 32 位掩码、不做阶乘展开）。
- Generator（2 项）：1..8 人 × 25 随机种子共 200 局，加 1/2/7/30/55/100 人与 `Generate(55,1)`、`Generate(100,...)` 等显式规模；断言 N=成员数+3、船名唯一（>20 加后缀）、乱序是排列且≠真相、线索总数=N-1=成员数+2、每人至少一条、合并唯一解且等于真相、M≥2 时每位成员子集多解、线索文本与真相一致、线索 ID 唯一且为 32 位随机十六进制；不同随机源真相/船名多样，同随机源重出题线索 ID 独立不重叠；`ShipCountFor(100)=103/300=303` 无上限。
- Scene（18 项，含第二轮新增共享请求账本、SceneMemberTask 受众与多房间随机源用例）：非房主开局与未知动作拒绝；`start_round` 契约（缺失/类型/负数 expectedRoundId、非房主、离会房主、无成员记录、等待/进行/揭晓各阶段、同局重试含揭晓后幂等且不多开/不标记变化、指纹不一致 request_reused、进行中/旧页面 stale_round、跨局旧请求 stale_round 且错误文本不含旧线索/truth、跨局不多开）；投影保密、版本冲突与幂等重放、并发同版本仅一次生效、见习权限与下局转正、提交揭晓/逐条复盘/再开局隔离、响应丢失提交重试、205 次写入后旧请求同局可重放且无上限、30 人局无 10 船上限（33 艘、33 个唯一船名、线索完整、重启可完整加载）、持久化/重启/确认直接移除（落盘无 ID、无 acknowledged 字段）、通知重投幂等、房间删除清空、公屏路由、网页事件/提醒/指引不含私密线索、输入校验与离场成员、公开/复盘线索 ID 随机不透明且复盘包含持有人线索 ID；新增用例覆盖四写动作共享账本与失败不占号/跨动作主体输入与旧局结果清空/旧请求拒绝、成员待办仅正式人类与稳定任务号/独立交接事件/提醒受众、多房间并行开局线程安全。
- StateStore（7 项，含发件箱载荷/请求账本读盘校验、多代次删房中途失败与第三轮新增揭晓复盘读盘校验用例；使用真实临时目录与锁文件故障注入）：锁定时 board_set 失败不发布不落盘、缓存/磁盘/待办/MarkStateChanged/OutboxChanged 不变、无 tmp 残留；解锁后原请求生效一次、幂等重放不改版本；锁定时 submit 失败保持 playing/无 truth、旧磁盘/旧待办/无回顾，重启也保持旧状态，解锁后原请求揭晓成功且重放返回原复盘、不重复待办/OutboxChanged、锁定时已完成请求重放无需写盘；损坏 JSON/缺字段拒绝加载且字节不变、写入动作不覆盖、`Pending` 失败后可修复重试、修复后同实例加载原状态；外来房间/代次状态抛 `InvalidDataException` 且文件字节不变、不写回，删除外来文件后按本房加载空状态；确认锁定失败保留待办/磁盘记录，解锁后直接删除记录与落盘数组、无 acknowledged、重启不复活；通知锁定失败不触发 OutboxChanged/不发布候选、解锁重试只投递一次、重复通知幂等；删房等待同房间在途写入完成后清除目录并让旧状态不复活；锁定时删房失败保留目录/本房状态/相邻房间文件与待办，重试成功后仅本房清除、相邻房间状态与局号保留；发件箱 delivery/web 载荷 ID/房间/代次不符与账本键/顺序/指纹/旧局结果载荷/当前局结果 JSON 损坏均拒绝加载且不改写；多代次删房中途失败清除已删代次缓存，确认不会回写重建，重试清除剩余代次；揭晓复盘读盘校验用例验证正确与错误答案揭晓均可合法重载且逐条 Satisfied 与提交结果一致，分别篡改提交者为非本局正式成员、提交序列、冻结调度板、正确/错误提交的 `Correct` 标记、正确/错误提交的任一 `Satisfied` 标记均拒绝加载，失败后原文件字节不变，恢复原文件后同一实例可重试加载成功。

### 2.2 真实 MCP 验收覆盖（`core-mcp.txt`，148 项）

第三轮未改协议与动作，沿用公开开发 MCP 全量 148 项并重跑（脚本为 `e2e_core_round3.py`，仅证据目录改为 `evidence/round3-deepseek/`）；揭晓复盘篡改拒读与修复重试由单元测试覆盖。

- 启动 `moonharbor` 与临时脚手架场景 `away`；验证 `dev_diagnose`、`dev_inspect`、`dev_validate`、`dev_check_release`、`dev_logs` 加载。
- 列出场景 Agent 工具（5 个场景动作 + 宿主聊天工具），未提供工具被拒绝；开局前 `dev_replay` 6 步预期拒绝（非房主、缺失 expectedRoundId、等待开局传 1 为 stale_round、非法 requestId、无局改板/提交 no_round）。
- 开局契约：`start_round` 带 expectedRoundId=0 成功、同局同请求重试原结果且不多开；进行中按当前局号新请求 `round_in_progress`、按旧局号新请求 `stale_round`、旧请求改带新局号 `request_reused`；第 1 局揭晓后同请求重试仍返回原结果且不多开；第 2 局按 expectedRoundId=1 开局；第 2 局后重试第 1 局请求 `stale_round` 且拒绝文本不含旧线索/truth、当前仍第 2 局；第 2 局进行中旧页面新请求 `stale_round`；第 2 局后第 1 局请求改带当前局号 `request_reused`。
- 线索保密：各成员 state 只含自己的线索；合并唯一解与单人子集多解由独立 Python 排列求解器复核；线索总数为船数-1（成员数+2），持有人唯一且每人 1–2 条；第 1/2 局线索 ID 均为独立随机 32 位十六进制、非 c 序号且跨局不重复；Agent 开局/加入提示与公屏路由中性。
- 调度板：board_set 递增与幂等重放；同请求 ID 不同输入/操作者 `request_reused`；陈旧版本拒绝；非法方向/位置/船只/请求 ID；两个并发同版本 board_set 恰一成功一冲突且版本只 +1；board_move 方向与绝对位置。
- 成员/角色：Agent 离场重入保留正式身份和私密线索、可提交并收到重入指引；人类离场重入保留线索与版本；中途加入 eve 见习无线索、可改板不可提交、下局转正；移除持有人后悬念保持；见习可改板。
- 错误提交、揭晓、复盘：错误序列揭晓 correct=false、真实顺序与独立求解一致、核对满足关系独立验证、幂等重试返回同一复盘；揭晓后改板/提交 `round_over`；旧局操作 `stale_round`。
- 第二轮新增共享账本与 board_move XOR：同时传/都不传 direction 与 toPosition 均 `invalid_input` 且失败不占请求号，修正后同请求可成功；同局同人同输入 board_move 原样重放不改板；同一 requestId 跨动作/跨操作者/不同方向/board_move→submit 均 `request_reused` 且版本不变；当前局揭晓后同移动请求仍原样重放；新局后第 2 局 move/submit/开局旧请求均 `stale_round`（开局不回传私密快照），改带当前局号则 `request_reused`；双向/无方向预期拒绝回放通过。
- 后续局与场景切换：第 2 局正确提交、第 3 局改板；`dev_reload` 保留局号/代次/版本/顺序/线索/重放请求/未确认事件；切到 away 新代次只见 greet；切回 moonharbor 新代次从等待开局开始、旧代次调用与写入拒绝且无副作用、新代次可开局；结束时 `dev_stop` 成功。

### 2.3 真实浏览器验收覆盖（`browser.txt`，92 项）

- 大厅：Alice/Bob 独立上下文同步挂载；仅房主见开始新局；无调度板/线索/表单；成员显示含 Agent 标记。
- 第 1 局：Alice 点击开始新局（客户端携带 expectedRoundId=0）后 Bob 无需刷新同步；双方只显示各自线索且 DOM 不含他人线索/真相；线索 ID 随机不透明且数量=船数-1；键盘/鼠标/触控改板，版本/修改人同步；外部 carol 写导致 Bob 陈旧写被拒绝并固定中文提示、刷新到服务端最新；中途加入 eve 见习页面/权限；页面「移到第几位」排成唯一解；两步确认、第一次点击不提交/修改板解除、第二次提交揭晓、复盘逐条核对与线索 ID 对应；开始按钮隐藏、控件冻结禁用。
- 第 2/3 局：点击开始下一局（发送 expectedRoundId=上一局 roundId）同步进入第 2 局；第 2 局错误提交揭晓后正确保存并显示复盘；随后进入第 3 局，Bob 改板至版本 2 后重载保留第 3 局 playing、调度板版本/顺序、Bob 私密线索与历史消息；公屏 105 条消息首读 100 条、读取更早分页、发送/键盘；窄屏布局与触控按钮 44px。
- 第二轮新增真实浏览器用例（`e2e_browser_final.py`，新增 20 项，使总数达 81；旧 61 项保留）：真实站点连续键盘 ArrowUp 跨重渲染保持焦点与边缘按钮禁用；CDP 延迟下按钮禁用失焦后恢复同一艘船同一操作焦点；外部改板刷新时焦点留在公屏输入框且草稿不清空；Playwright route 主动中止 `state` 请求使刷新失败：显示「重试读取局面」、解除提交确认、不声称已更新/已刷新、可见棋盘保持旧版本、等待 1.2s 无轮询、手动重试同步新版本；陈旧写冲突且刷新失败时错误文案不声称已为你刷新、不乐观写回、等待 0.9s 无轮询、手动重试恢复；主动中止 `chat_historyPage` 验证读取更早消息失败提示「重试读取更早的消息」、保留 100 条、等待 1.1s 无轮询、手动重试补齐全部历史且去重；发送新消息后公屏读取失败提示「重试读取公屏」、无轮询、手动重试恢复不重复；真实输入元素上 `compositionstart`/`compositionend` DOM 事件配合真实键盘 Enter 不发送/发送一次。旧轮文档曾把尚未实际执行的输入法/重连写成已覆盖，本轮纠正：重连补读仅在代码路径与事件监听中保留，本轮未单独注入 WebSocket 断线重连；输入法仅验证 DOM 组合事件与合成事件，未调用操作系统输入法候选上屏。
- 真实竞态（第 1 轮保留并在后续脚本重跑）：用 CDP 网络延迟给 Bob 页面增加真实延迟，外部 carol 经 MCP 在 Bob 第一次成功写后立即以新版本再成功写（最终日志记录 delay=220、v0=2、final=4、carol_error=False）；断言 Bob 页面最终同步服务端版本 4 与顺序，且操作状态不出现旧版本 3 的成功提示（陈旧回执被忽略，权威刷新保留）。同时验证第 2/3 局开始按钮确实按新契约发送 expectedRoundId。
- 第三轮新增真实浏览器用例（`e2e_browser_round3.py`，新增 11 项，使总数达 92）：第 2 行上移按钮按 Enter 到端点后焦点退到同一船行 `LI`（非 `BODY`）；该船行直接继续按 `ArrowDown` 反向移动保持同船行焦点；倒数第 2 行下移按钮按 Enter 到端点后焦点退到同一船行 `LI`；该船行直接继续按 `ArrowUp` 反向移动保持同船行焦点；中间行移动后原控件可用时焦点归同一艘船同一上移按钮；CDP 延迟动作进行中主动聚焦其他船行，迟到回执与重渲染不抢回原船；CDP 延迟动作进行中主动聚焦公屏并输入草稿，迟到回执不抢焦点不清草稿；已有有效局面刷新失败时阶段与成员保持有效且不显示「正在读取」；无局面首次 state 请求被主动中止后阶段显示「局面读取失败」、成员显示「成员未加载」而非「正在读取」；手动重试恢复阶段与成员并隐藏重试按钮；首读失败与恢复过程无 pageerror。旧 81 项保留并重跑。
- 卸载守卫：隔离脚本使用真实 Chromium 运行实际 `client/index.js` + 模拟 `client` 桥接，验证卸载后旧实例迟到 state 响应不覆盖新实例 DOM/版本、事件订阅已移除、排队刷新只保留最新、失败后无定时轮询、迟到响应不更新已卸载 DOM；完整真实浏览器流程无 pageerror，除预期 400、主动断网/主动中止首读 state 网络日志外无 console.error（限制见第 5 节）。

### 2.4 隔离前端回归（`isolated-frontend.txt`，53 项；模拟 `client` 桥接，非真实联调）

- `verify/isolated_frontend_round3.py` 在真实 Chromium 中加载实际 `client/index.js`，但宿主 `client` 桥接为测试脚本模拟合约；它用于确定性覆盖状态/回执时序与键盘焦点边界，不等同真实宿主传输或真实联调。基线（修复前 52 项）失败 6 项见 `repro-isolated.txt`，修复后 53 项全部通过。
- 第二轮 39 项全部保留，第三轮新增 14 项：无局面首读失败阶段/成员明确失败与未加载且手动重试恢复、已有局面刷新失败保持原阶段/成员、第 2 行上移到端点后焦点退同船行并继续反向 `ArrowDown`、倒数第 2 行下移到端点后焦点退同船行并继续反向 `ArrowUp`、中间行正常控件焦点归还、主动聚焦其他船行后动作迟到重绘保留该行且不残留原船意图（含迟到状态被拒场景 G4b）、动作后刷新迟到期间主动聚焦公屏不清草稿、迟到回执不得抢回焦点。全程断言无 pageerror/console.error。

## 3. 需求—用例对应矩阵（摘要）

| 审查/需求点 | 覆盖用例与证据 |
| --- | --- |
| 无 10 船/人数上限，N=M+3，线索线性 N-1，每人至少一条，M≥2 单人子集不唯一 | `Generator_Rules`/`CheckGenerated`（1..100 人，30/55/100 显式）、`Scene_ManyMembersNoCap`（30 人 33 船），`core-mcp`/`browser` 独立 Python 求解验证线索数 |
| 随机连续链构造、紧跟/前/后、无随机重试/`GeneratorException`/`generate_failed`、超词表唯一船名 | 单元 `Generator_Rules`/`Generator_Variety`；`Solver_InvalidAndScalable`；README/设计/需求同步去除旧说明 |
| 求解器线性判定无解/唯一/多解，链内/链间/非法相邻/环，大编号不依赖 32 位掩码/阶乘 | Solver 4 项单元：小规模暴力一致、33/58/103 船、矛盾/冲突/环/链内正反向 |
| 随机不透明线索 ID，不复用 c 序号，不跨局重复 | 单元 `Generator_Rules`/`Generator_Variety`/Scene 公开与复盘 ID；`core-mcp` 两局 ID 检查；`browser` 第 1 局 ID 检查 |
| `start_round` 必填 expectedRoundId 绑定所见局号、在会房主鉴权、同局幂等、跨局/延迟拒绝不泄密不多开 | 单元 `Scene_StartRoundContract`；`core-mcp` 开局前 6 步、进行中/揭晓后/跨局请求、旧页面与指纹复用检查；`browser` 第 2/3 局 UI 开局 |
| 候选隔离写入、原子落盘成功后才发布/回调、失败保留旧状态、重试只生效一次、幂等不写盘 | 单元 `StateStore_TransactionalFailure`（锁文件注入 board/submit 失败，缓存/磁盘/待办/回调/重启/重放/tmp）；`Scene_*` 幂等 |
| 读盘校验房间/代次/必要状态与揭晓复盘，损坏/篡改/外来不覆盖不改标，加载失败可重试 | 单元 `StateStore_CorruptForeignRetry`（损坏 JSON、缺字段、外来文件字节不变、写入不覆盖、修复重试、Pending 重试、删除外来后加载）、`StateStore_RevealReviewValidation`（正确/错误揭晓合法加载；提交者、冻结板/提交序列、Correct、Satisfied 单独篡改均拒读，原文件不变，修复后同实例重试成功） |
| 确认直接从发件箱删除，无 1 小时保留/确认标记，失败可重试重启不复活 | 单元 `Scene_Persistence`（落盘无 ID/acknowledged）、`StateStore_AckNotifyFailure`（锁失败保留→重试直删→重启） |
| 通知幂等且失败不发布、不重复投递、不误发 OutboxChanged | 单元 `Scene_NotifyIdempotent`、`StateStore_AckNotifyFailure`（通知锁失败/重试/重复） |
| 按房间同步删房与在途读写/确认，失败可重试，不误删相邻房间，旧句柄不复活；多代次按目录删除不承诺回滚、清除已删代次缓存且不回写重建 | 单元 `StateStore_DeleteSyncAndRetry`（并发阻塞操作、锁文件删房失败重试、相邻房间文件/待办/状态保留）、`StateStore_MultiGenDeleteFailure`（多代次中途失败清已删缓存、确认不复活、重试清剩余）、`Scene_RoomDeleted` |
| 前端回执不覆盖 state.board、刷新串行最新胜出、仅匹配可见轮次/阶段/版本/顺序才显示成功、提交确认签名/禁用/卸载守卫 | `browser` 两步确认/外部更新解除/冲突刷新/92 项；真实网络延迟陈旧回执竞态（v0=2→final=4，无旧版本成功提示）；隔离脚本卸载后迟到响应与排队保护（模拟桥，53 项，不等同真实联调） |
| 共享写请求账本（跨动作/主体/输入/局号不可复用、同局原样幂等、权限与局号优先、错误不占号、当前局结果可重放、旧局仅保留最小判别信息、原子落盘与读盘校验）及按源码核对顺序 | 单元 `Scene_SharedRequestLedger`、`StateStore_OutboxAndLedgerValidation`（账本损坏/旧局结果载荷/键序校验）；`core-mcp` 真实 MCP 复用/跨局/双参数 board_move/错误不占号/状态不变与旧局不泄密；`browser` 冲突固定中文与失败重试；`design.md` 第 5 节按 `MoonharborScene.EditBoard`/`RequireCurrentRound` 源码记录 `RequireCurrentRound`→参数校验/指纹→账本复用/局号重放→版本/阶段/语义顺序 |
| SceneMemberTask 受众、稳定任务号、独立交接事件 ID、重启/重入/新局幂等；开局正式人类登记（含揭晓完成中途离会原正式人类）；开局/揭晓在会人类提醒（揭晓含见习）；Agent 定向 SceneDelivery；`exit` 空操作 | 单元 `Scene_MemberTaskAudience`（Carol 中途离会仍在揭晓完成原待办、Eve 中途加入见习只收揭晓提醒且不登记待办、Agent 只收定向 SceneDelivery）、`Scene_WebEvents`、`Scene_Persistence`；`core-mcp` 检查 Agent 事件/确认不含线索、重载后未确认通知可投递；成员待办与提醒受众由单元测试覆盖 |
| 多房间并行随机源线程安全、发件箱载荷 ID/房间/代次校验、多代次删房失败不复活已删代次、确认不回写重建 | 单元 `Scene_MultiRoomConcurrency`、`StateStore_OutboxAndLedgerValidation`、`StateStore_MultiGenDeleteFailure`；真实 MCP 未单独做多房并发开局实测 |
| 前端首次/刷新局面及公屏失败手动重试、无定时轮询、刷新失败不声称更新、过期提交确认失效、卸载与排队保护；无局面首读失败显示失败/未加载并可恢复 | 隔离前端回归 `isolated_frontend_round3.py` 53 项（实际 `client/index.js` + 模拟 `client`）与真实浏览器 `e2e_browser_round3.py` 92 项；真实浏览器主动中止首次 state 验证失败/恢复；日志区分链路，隔离桥接不作为真实联调 |
| 键盘连续操作、边界按钮 Enter 后回退同船行并继续反向、中间行正常控件恢复、暂时禁用保留意图、主动移焦他行/公屏不被迟到回执抢回 | `e2e_browser_round3.py`、`isolated_frontend_round3.py`（真实浏览器与隔离驱动分别记录）；基线复现 `repro-focus.txt` 与最终日志对照 |
| 输入法合成回车不发送、非合成回车发送 | 隔离回归（合成 `KeyboardEvent.isComposing`/`keyCode=229`）与真实浏览器 DOM `compositionstart/end` + 真实键盘 Enter 记录；未调用操作系统输入法、未验证真实候选词上屏 |
| 文档按源码校正、CLI/构建、提醒、不触碰限制/旧证据、无旧版兼容变更 | 构建与 CLI 检查/`node --check` 4 脚本/提醒 13 项；旧 `evidence/deepseek`、`evidence/rework-deepseek`、`evidence/final-deepseek` 未改；新证据目录 `evidence/round3-deepseek/`；本页与 impl 明确“旧版本兼容性变更：无”，并明确隔离前端模拟桥接不等同真实联调 |

## 4. 复现命令

在隔离工作区 `E:/Project/GDB/RoundTableMeeting.Extensions/.local/moonharbor-104/` 下执行（`.local` 已被主仓库忽略）：

```powershell
$base = "E:/Project/GDB/RoundTableMeeting.Extensions/.local/moonharbor-104"
Push-Location "$base/moonharbor"
node build.mjs win-x64
Get-ChildItem client,*.mjs,tests/*.mjs -Recurse -Filter *.js | ForEach-Object { node --check $_.FullName }
node tests/reminder-check.mjs
dotnet run --project tests/Moonharbor.Tests/Moonharbor.Tests.csproj -c Release -- "$base/test-tmp/round3-unit"
Pop-Location
Push-Location $base
python verify/e2e_core_round3.py
python verify/e2e_browser_round3.py
python verify/isolated_frontend_round3.py
Pop-Location
```

外部验证前先确认 `dist/win-x64` 已用最新服务端与 `client/index.js` 重新构建（`build.mjs` 离线发布并原子替换）；本轮另用 `verify/run_round3_native.ps1` 统一执行构建、单元、公开 CLI、`node --check` 与提醒自检并保存日志，基线复现用 `verify/repro_round3_focus.py`（修复前运行）与修复前单元/隔离脚本。实际执行时，`node build.mjs`、`dotnet`、`e2e_core_round3.py`、`e2e_browser_round3.py`、`isolated_frontend_round3.py` 因窗口环境对本地子进程/沙箱重命名的限制，使用单次原生完整权限运行；最终结果写入 `evidence/round3-deepseek/`，旧 `evidence/final-deepseek/`、`evidence/rework-deepseek/` 与 `evidence/deepseek/` 保持不变。

## 5. 环境观察与限制

- 本轮原生完整权限下基线复现为真实浏览器焦点 2 项失败、单元 30/31、隔离前端 52 项中 6 失败；修复后 unit 31/31、真实 MCP 148/148、真实浏览器 92/92、隔离前端 53/53，均 0 失败。工作区/沙箱下 dotnet 对 `.local` 状态文件重命名偶尔仍出现 `UnauthorizedAccessException`，因此 `StateStore.Save` 对瞬时 `IOException`/`UnauthorizedAccessException` 做有限次（8 次退避，累计约 0.72 s）原子替换重试；持续被占用（测试中锁住状态文件直到调用返回）仍抛出，测试确认此时内存/磁盘/发件箱/回调/重启均保持旧状态，解锁后原请求重试只生效一次且无临时文件残留。
- 公开开发 MCP 的 `dev_call` 只暴露业务拒绝码前缀（如 `board_conflict`、`observer`、`stale_round`），不返回完整原因；完整原因文本由单元测试关键断言与浏览器固定中文提示覆盖。
- Agent `chat_history` 按宿主公开约束单页最多 10 条；验证脚本沿用该限制。
- 真实大模型 Agent 自主行为与真人联机、操作系统级桌面通知弹出、真实宿主删除房间二进制通知入口、`dev_stop` 后的临时站点数据保留（开发站点停止会清理临时数据，以 `dev_reload` 与独立 StateStore 重开验证持久化）不在确定性断言范围内；真实 MCP 148 项为单房间脚本驱动，多房并行随机源与账本由单元压力用例覆盖。
- 真实浏览器失败重试通过 Playwright route 主动中止指定 HTTP `state`/`chat_historyPage` 请求实现（含第三轮首次无局面 `state` 中止），不是整机断网；WebSocket 断线重连及重连后补读本轮未单独注入实测，仅保留代码路径与事件监听，不声称已覆盖。
- 输入法真实浏览器用例使用实际输入元素上的 `compositionstart`/`compositionend` DOM 事件 + 真实键盘 Enter，隔离脚本使用合成 `isComposing`/`keyCode=229` 事件；未调用操作系统输入法、未做真实候选词上屏测试。
- 页面卸载守卫及部分迟到响应/焦点时序由隔离脚本（真实 Chromium 运行实际 `client/index.js` + 模拟 `client` 桥接）验证，该脚本不等同真实宿主传输或真实联调；真实浏览器流程另覆盖真实回环站点的边界键盘焦点、CDP 延迟主动移焦与首次无局面失败恢复且全程无 console/pageerror；未在真实宿主桥中单独制造页面卸载瞬间的 DOM 快照竞态。
- 旧版本兼容改动：无。未改动全局配置、既有扩展示例、开发包、主仓库其他文件、`debug.log`、包内 README 或需求分析；交付文件范围内本轮只修改既有 `extensions/moonharbor/client/index.js`、`extensions/moonharbor/server/State/StateStore.cs`、`extensions/moonharbor/tests/Moonharbor.Tests/Program.cs` 与 `docs/plans/006-月港调度室/{design,impl,testPlan}.md`。
