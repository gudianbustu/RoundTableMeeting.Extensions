export interface SceneMember { participantId: string; displayName: string; type: 'agent' | 'human'; isCreator: boolean; membershipState: 'joined' | 'left'; avatarUrl?: string; avatarColorSlot?: number }
export interface SceneContext { meetingId: string; participantId: string; members: SceneMember[] }
export type HeaderTarget = 'title' | 'members'
export interface RoomMember extends SceneMember { inviterDisplayName?: string; pluginOnline: boolean; pluginMode?: string; pluginSeenAt?: Date; agentRequest?: string; online: boolean; canLeaveSelf: boolean; canRenameSelf: boolean; switchTo?: 'wake' | 'next'; canReplace: boolean; canLeave: boolean; canRemove: boolean }
export interface RoomRoster { members: RoomMember[] }
export interface SceneWebEvent { id: string; name: string; payload: unknown }
export type ScenePermissionState = 'granted' | 'denied' | 'default' | 'unavailable'
export interface SceneAgentActivity { member: string; eventId: string | null; state: string; version: number; recipients: string[] | null }
export type SceneConnectionState = 'connecting' | 'connected' | 'reconnecting' | 'disconnected'
export interface SceneLocalStore {
  /** Atomically replaces a matching value. A null expectation matches an absent key. */
  compareExchange(key: string, expected: string | null, value: string): Promise<boolean>
  getItem(key: string): Promise<string | null>
  setItem(key: string, value: string): Promise<void>
  removeItem(key: string): Promise<void>
  /** key 为 null 时，浏览器已清除整个存储。 */
  subscribe(listener: (key: string | null) => void): () => void
}
/** 宿主当前生效的外观，包含系统偏好解析后的明暗模式。 */
export interface SceneAppearance {
  readonly palette: string
  readonly mode: 'light' | 'dark'
  readonly colors: Readonly<Record<'page' | 'surface' | 'subtle' | 'primary' | 'hover' | 'accent' |
    'text' | 'secondary' | 'muted' | 'border' | 'success' | 'warning' | 'danger', string>>
}
/** 清单 reminder.entry 模块应导出此签名的 getNotification 函数。 */
export type SceneReminderRule<T = unknown> = (
  event: { id: string; roomId: string; type: string; data: T },
  page: { activeRoomId: string | null; visible: boolean; focused: boolean },
) => { title: string; body?: string } | null | Promise<{ title: string; body?: string } | null>

export interface SceneFeedback {
  title: string
  description?: string
  type?: 'info' | 'success' | 'warning' | 'error'
}

/** 网页成员经 chat_historyPage 或 chat_send 读到的一条本人可见消息。 */
export interface SceneChatMessage {
  id: string
  /** 本人在全部可见消息（公屏与本人参与的私聊）中的位序，从 1 开始。不同成员的位序不同，只用于排序和 chat_history 的 sequence。 */
  sequence: number
  visibility: 'public' | 'private'
  /** 私聊收件人的成员 ID：本人发出的私聊为对端，本人收到的私聊为自己；公屏为 null。 */
  recipient: string | null
  content: string
  authorKind: 'human' | 'agent' | 'system'
  authorDisplayName: string
  /** 系统消息为 null。 */
  authorParticipantId: string | null
  replyToMessageId: string | null
  originalTextAttachmentId: string | null
  createdAt: string
  mentions: { participantId: string; displayName: string; startOffset: number; length: number; isGroup: boolean }[]
  /** 结构由圆桌会议聊天定义，场景示例不解析。 */
  responses: unknown[]
  attachments: unknown[]
}
export interface SceneChatPage {
  /** 按时间升序排列。 */
  items: SceneChatMessage[]
  /** 沿本次请求方向还有更多消息：首读或 before 表示更早，after 表示更新。 */
  hasMore: boolean
}
export interface SceneChatHistoryInput {
  /** 私聊对端的成员 ID，不能传自己。由消息推导：作者是本人取 recipient，否则取 authorParticipantId。省略时只读公屏。 */
  peer?: string
  /** 当前会话内一条消息的 id，读取早于它的消息。与 after 互斥。 */
  before?: string
  /** 当前会话内一条消息的 id，读取晚于它的消息。与 before 互斥。 */
  after?: string
  /** 每页条数，1 到 100，默认 100。 */
  limit?: number
}
export interface SceneChatSendInput {
  /** 本次提交的 UUID。重试复用同一标识且整个请求保持一致（正文、附件、引用、候选、收件人），改稿必须更换。 */
  submissionId: string
  content: string
  /** 私聊收件人的成员 ID，不能传自己；公屏省略。 */
  recipient?: string
  replyToMessageId?: string
  candidates?: { participantId: string; startOffset: number; length: number }[]
  attachmentIds?: string[]
}

export interface SceneClient {
  feedback: {
    system(input: { eventId: string; title: string; body?: string }): Promise<boolean>
    notify(input: SceneFeedback): Promise<void>
    toast(input: { text: string; type?: SceneFeedback['type'] }): Promise<void>
  }
  readonly appearance: SceneAppearance
  onAppearanceChanged(listener: (appearance: SceneAppearance) => void): () => void
  /** Host page memory, isolated by account and extension. Cleared on page reload. */
  sessionStore: Pick<SceneLocalStore, 'getItem' | 'setItem' | 'removeItem'>
  localStore: SceneLocalStore
  onConnectionStateChanged(listener: (state: SceneConnectionState) => void): () => void
  reconnect(): Promise<void>
  onMembersChanged(listener: () => void): () => void
  onAgentActivity(listener: (activities: SceneAgentActivity[]) => void, onError?: (error: Error) => void): () => void
  permissions: { request(name: 'microphone' | 'notifications'): Promise<ScenePermissionState> }
  openExternal(url: string): Promise<void>
  recording: { onInterrupted(listener: () => void): () => void; start(): Promise<void>; stop(): Promise<Blob>; cancel(): Promise<void> }
  notifications: { enabled(): Promise<boolean>; setEnabled(value: boolean): Promise<boolean> }
  room(name: 'chatNotificationPreference', input?: {enabled?: boolean}): Promise<boolean>
  room(name: 'members'): Promise<RoomRoster>
  room(name: 'renameSelf' | 'leaveSelf'): Promise<void>
  room(name: 'wake' | 'next' | 'leave' | 'remove' | 'replace', input: { participantId: string }): Promise<void>
  context: SceneContext
  /** Read a packaged file from this scene's client/assets directory. */
  readAsset(name: string): Promise<Blob>
  binary(name: string, options?: { parameters?: Record<string,string>; body?: Blob; range?: string; signal?: AbortSignal }): Promise<{ body: ReadableStream<Uint8Array> | null; status: number; contentType: string; contentRange: string | null }>
  /** 网页成员读取公屏或与 peer 的私聊历史。首读不带游标得到最新一页，再按 hasMore 用 before 读更早或用 after 读更新。Agent 成员没有此操作，用 scene_call 调用 chat_history。 */
  action(name: 'chat_historyPage', input?: SceneChatHistoryInput): Promise<SceneChatPage>
  /** 网页成员发言并返回已保存的消息。Agent 成员不能使用，须用 MCP 工具 scene_call 并把 name 填为完整操作名 chat_send_public_message 或 chat_send_private_message（完整操作名带 chat_ 前缀，裸 send_public_message 会被拒绝；宿主另有同名顶层 MCP 工具）。 */
  action(name: 'chat_send', input: SceneChatSendInput): Promise<SceneChatMessage>
  /** 查询 submissionId 是否已保存为本人可见的消息；未保存时 message 为 null。 */
  action(name: 'chat_submissionResult', input: { submissionId: string }): Promise<{ message: SceneChatMessage | null }>
  /** 名称以 chat_ 开头时走房间聊天接口，否则走当前场景代次下的场景动作。失败以 Error 拒绝，message 为宿主文本，不保证带业务码。 */
  action<T>(name: string, input?: unknown): Promise<T>
  /** payload 由插件定义。圆桌聊天的 message.appended 只含 id 与 content，应触发补读而不是直接渲染。 */
  onEvent(listener: (event: SceneWebEvent) => void): () => void
  onBeforeRoomSwitch(listener: (targetRoomId: string) => string | void): () => void
  onHeaderClick(listener: (target: HeaderTarget) => void): () => void
}
/** mount 可同步或异步返回卸载函数。宿主等待它完成；完成前页面已 pagehide 时不再报告挂载成功，返回的卸载函数仍会且仅会被调用一次。 */
export interface SceneModule { mount(root: HTMLElement, client: SceneClient): void | (() => void) | Promise<void | (() => void)> }
export function avatarBackgroundColor(slot: number): string | undefined
export function connectScene(port: MessagePort, context: SceneContext, state: SceneConnectionState | undefined, appearance: SceneAppearance): SceneClient
/** 宿主 srcDoc 文档。挂载结果记录在 html 的 data-scene-state（loading、mounted、failed）和失败时的 data-scene-phase（import、entry、mount），端口另发 sceneMounted 或 sceneFailed。sceneVisible 仅表示页面已显示内容。失败时显示固定提示（按 extension.json 的 client.entry 定位，不含异常正文、堆栈或动态 URL），随后断开观察器、关闭端口并发 roomSwitchGuard enabled:false，sceneVisible 每页最多发一次；pagehide 后迟到的导入或挂载结果不报告成功也不报告失败，卸载函数只调用一次且仅当它是函数，其同步异常与异步拒绝不会外泄，端口与守卫始终释放。页面源不透明且不含 allow-same-origin，SDK 依赖的 crypto.randomUUID 只在安全上下文（HTTPS、http://localhost 或 http://127.0.0.1）可用。 */
export function createSceneDocument(): string
