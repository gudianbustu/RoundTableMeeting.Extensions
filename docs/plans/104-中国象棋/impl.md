# 中国象棋实现

## 构建与安装

[插件目录](../../../extensions/xiangqi/)包含清单、前端、服务端、构建脚本和验收脚本。清单 ID 为 `xiangqi`，归入「棋类」。在仓库根目录执行以下命令使用已安装的开发包构建并测试插件。

```powershell
pwsh -NoProfile -File extensions/xiangqi/build.ps1 -Configuration Debug -Test
```

宿主从 `extensions/xiangqi/extension.json` 加载 `server/Xiangqi.Extension.dll` 与 `client/index.js`。启动本次构建的宿主后，房主可在创建会议或切换场景时选择「中国象棋」。市场发布和离线组装见根目录 README，宿主须支持按事件撤回行动。

## 页面与动作

[客户端入口](../../../extensions/xiangqi/client/index.js)挂载棋桌、成员面板和公屏。收到场景更新、成员变化和重连事件时重新读棋局。只接受当前场景代次中版本不低于已显示版本的结果。选子绑定选中时的版本。回看从初始盘面重放指定步数，不提交场景动作。

[XiangqiScene](../../../extensions/xiangqi/server/Xiangqi.Extension/XiangqiScene.cs) 处理网页和 MCP 请求。AI 通过 `scene_tools` 发现可用操作，使用当前房间及代次调用 `scene_call`。下表省略动作名前缀 `xiangqi_`。写操作都携带操作标识 `operationId` 和所见版本 `expectedRevision`，表内只列额外参数。

| 动作 | 参数 | 授权与效果 |
| --- | --- | --- |
| read | 无 | 在会成员读取盘面、棋谱、轮次、申请和合法走法 |
| simulate | expectedRevision、moves | 当手棋手按当前版本私下推演中文着法序列。只读，不使用 operationId |
| seat / unseat | color，入座另传 participantId | 在会人类为自己或在会 AI 安排棋位 |
| start / reset | 无 | 任意在会人类开局或从终局、中止状态回到候场 |
| move | from、to | 当前行棋方选择一个合法起止点组合 |
| undo / draw | 无 | 棋手提出悔棋或求和 |
| accept / decline | 无 | 对方棋手同意或拒绝当前申请 |
| withdraw | 无 | 原申请人撤回 |
| resign | 无 | 棋手本人认输，等待期间也可执行 |

入座、离座、开局与返回候场只由人类操作，不列入 AI 工具清单。服务端按成员身份独立校验权限。相同操作标识和相同参数重试时返回最新棋局，不重复推进。同一成员复用标识并修改业务参数时拒绝调用。

## 行棋分析与推演

[XiangqiAnalysis](../../../extensions/xiangqi/server/Xiangqi.Extension/XiangqiAnalysis.cs) 为行棋待办和模拟结果生成相同的分析。网页读取、实际落子回执和协商待办无需展开候选着法。棋规负责判断每个应手是否有效，排除被牵制、将帅照面和无法应将的吃法。

| 字段 | 含义 |
| --- | --- |
| `boardText` | 黑方在上，红方在下。行首编号加从左起的列偏移即 `board` 中的位置 |
| `threats` | 对方当前的合法吃法。包含受攻子 `piece`、位置 `position`、攻击起点 `from`、吃法 `opponentMove`、炮架位置 `screen`、同点回吃能力 `canRecapture` 和回吃着法 `recaptures`。解围着法 `defenses` 使该子不再受到任何直接攻击 |
| `legal[].win` | 落子后对方无合法应手。获胜时 `winReason` 标明将死或困毙 |
| `legal[].opponentCanWin` | 对方有立即获胜的应手。`winningReplies` 给出相应的记谱及原因 |
| `legal[].movedPieceCanBeCaptured` | 对方下一着可合法吃掉刚移动的棋子 |
| `legal[].threatsAfterMove` | 走后全盘可能被吃的棋子、位置、对方吃法和己方合法回吃。每种吃法独立计算 |

例如红方在初始局面通过 `scene_call` 调用 `xiangqi_simulate`，将 `expectedRevision` 设为当前版本，`moves` 传入 `["炮二平五", "马８进７", "炮五进四"]`。黑方记谱使用全角数字，直接复制各着 `notation`。返回 `simulation: true`，`revision` 保持原值，`moves` 只含本次推演。此时 `turn` 为黑方，合法应手包括「马７进５」吃红炮。继续推演时从实盘起传入完整序列。

模拟从 `XiangqiStore.Read` 读取局面，在独立副本上保留历史位置用于判重，复用 `XiangqiMatch` 的落子过程。版本过期、非当手、协商中、着法非法或在终局后续走都会拒绝。调用不进入写事务，不写入操作记录、发件箱或页面通知。

## 棋规、存储与交接

- [XiangqiRules](../../../extensions/xiangqi/server/Xiangqi.Extension/XiangqiRules.cs) 用 90 个字符表示盘面。大写为红方，小写为黑方，`K A B N R C P` 依次表示将帅、士、象、马、车、炮、兵卒，空位为点号。先检查棋子走法，再模拟移动排除自陷被将和将帅照面。合法走法附记谱、被吃子及将军标记。
- [XiangqiMatch](../../../extensions/xiangqi/server/Xiangqi.Extension/XiangqiMatch.cs) 保存每一着和对应局面。生成对方走法后，无合法走法时按是否被将军区分将死和困毙。重复检查只比较同一行棋方的历史局面。悔棋以发起人最后一着为起点同步截断棋谱和局面序列。
- [XiangqiStore](../../../extensions/xiangqi/server/Xiangqi.Extension/XiangqiStore.cs) 在扩展根目录维护 `xiangqi.db`。房间和场景代次隔离状态。棋局、操作记录和发件箱在同一 SQLite 写事务提交。离场交接按成员去重，正式重新入场后允许处理新的离场事件。清位或中止时向页面发送 `state.changed`。删房时清理该房间所有代次的数据。
- [XiangqiGuide](../../../extensions/xiangqi/server/Xiangqi.Extension/XiangqiGuide.cs) 生成 AI 指引和结构化数据。行棋待办携带本手合法走法和预填的动作参数，答复待办附申请内容，悔棋列明拟撤销的着法。完整棋谱可按需读取。公屏按点名和对手身份合并通知，不产生行棋权。
- 棋手的交流提示随开局、行棋、协商和终局下发。行棋成功后按返回的 `moves` 末项报招，悔棋后以恢复的棋谱为准。公屏发送失败不重试已经成功的棋局操作。[XiangqiScene.RouteChat](../../../extensions/xiangqi/server/Xiangqi.Extension/XiangqiScene.cs) 在聊天通知中附上接话指引，沿用现有通知类型和收件人。
- 状态变化后，原行动即失去业务效力。扩展删除尚未交接的旧行动，并在新待办前发出带 `WithdrawActionId` 的撤回记录。宿主按场景、成员及代次撤回对应未完成行动。异步交接期间可能已领取旧待办，此时通过版本校验阻止执行，AI 重新核对棋局。
