import { createElement } from 'react'
import { createRoot } from 'react-dom/client'
import { RoomPublicChat } from '@roundtable/scene-kit/chat'
import { observePublicUnread } from '@roundtable/scene-kit/unread'
import { mountMemberSidebar } from '@roundtable/scene-kit/sidebar'
import { Table } from './Table.jsx'
import './soup.css'

export function mount(root, client) {
  const shell = document.createElement('main')
  const board = document.createElement('div')
  shell.className = 'soup-shell'
  shell.append(board)
  root.replaceChildren(shell)
  const view = createRoot(board)
  let members = client.context.members, state, busy = false, error = '', unread = 0, active = true
  const me = client.context.participantId
  const render = () => {
    if (active) view.render(createElement(Table, { key: state ? state.roundId + ':' + (state.host === me) : '',
      state, members, me, send, busy, unread, error, refresh:read, chat:()=>sidebar.openChat() }))
  }
  function fail(e) { error = String(e.message ?? e); render() }
  const sidebar = mountMemberSidebar(shell, client, {
    chat: () => createElement(RoomPublicChat, {client}),
    members: () => members,
    badge: m => state?.host === m.participantId ? '主持人' : state?.players.includes(m.participantId) ? '玩家' : '旁观',
    refresh: roster, onError:fail
  })
  function appearance({mode,colors}) {
    shell.style.colorScheme = mode
    for (const [key,value] of Object.entries(colors)) document.documentElement.style.setProperty('--rt-' + key,value)
    sidebar.update()
  }
  appearance(client.appearance)
  async function roster() {
    try {
      const result = await client.room('members')
      if (active) { members = result.members; sidebar.update(); render() }
    } catch(e) { fail(e) }
  }
  function accept(next) {
    if (!active || (state && next.revision < state.revision)) return
    state = next
    sidebar.update()
    render()
  }
  async function read() {
    try { accept(await client.action('soup_state')) } catch(e) { fail(e) }
  }
  async function send(name, data = {}) {
    if (busy || !state.actions.includes(name)) return false
    busy = true
    error = ''
    render()
    const input = {roundId:state.roundId, operationId:crypto.randomUUID(), ...data}
    if (['ask','pass','solve','answer','judge','start','reveal'].includes(name)) input.turnId = state.turnId
    try {
      accept(await client.action('soup_' + name, input))
      return true
    } catch(e) { fail(e); await read(); return false }
    finally { busy = false; render() }
  }
  const stops = [
    client.onAppearanceChanged(appearance),
    client.onMembersChanged(()=>{ void roster(); void read() }),
    client.onEvent(e=>{ if(e.name === 'state.changed') void read() }),
    observePublicUnread(client, n=>{ unread=n; render() },fail)
  ]
  void roster()
  void read()
  return ()=>{ active=false; stops.forEach(stop=>stop()); sidebar.dispose(); view.unmount() }
}
