import { createElement } from 'react'
import { createRoot } from 'react-dom/client'
import { RoomPublicChat } from '@roundtable/scene-kit/chat'
import { observePublicUnread } from '@roundtable/scene-kit/unread'
import { mountMemberSidebar } from '@roundtable/scene-kit/sidebar'
import { XiangqiTable } from './Table.jsx'
import './xiangqi.css'

export function mount(root, client) {
  const shell = document.createElement('div')
  shell.className = 'xq-shell'
  const table = document.createElement('div')
  table.className = 'xq-stage'
  shell.append(table)
  root.replaceChildren(shell)
  const view = createRoot(table)
  const me = client.context.participantId
  let members = client.context.members, state, busy = false, unread = 0, error = '', active = true
  const sidebar = mountMemberSidebar(shell, client, {
    chat: () => createElement(RoomPublicChat, { client }),
    members: () => members,
    badge: m => state?.red?.participantId === m.participantId ? '红方'
      : state?.black?.participantId === m.participantId ? '黑方' : '观战',
    refresh: roster, onError: fail
  })

  function render() {
    if (!active) return
    const revision = state?.revision
    view.render(createElement(XiangqiTable, {
      state, me, members, busy, unread, error,
      send: (name, data) => send(revision, name, data),
      chat: () => sidebar.openChat(),
      refresh: () => { error = ''; render(); void read(); void roster() }
    }))
  }
  function fail(reason) {
    error = String(reason.message ?? reason)
    render()
  }
  function appearance({ mode, colors }) {
    shell.style.colorScheme = mode
    shell.dataset.mode = mode
    for (const [key, value] of Object.entries(colors)) document.documentElement.style.setProperty('--rt-' + key, value)
    sidebar.update()
  }
  async function roster() {
    try {
      const result = await client.room('members')
      if (!active) return
      members = result.members
      sidebar.update()
      render()
    } catch (e) { fail(e) }
  }
  function accept(next) {
    if (!active || (state && (next.sceneGeneration !== state.sceneGeneration || next.revision < state.revision))) return
    state = next
    sidebar.update()
    render()
  }
  async function read() {
    try { accept(await client.action('xiangqi_read')) } catch (e) { fail(e) }
  }
  async function send(expectedRevision, name, data = {}) {
    if (busy || !state || !active) return
    const input = { operationId: crypto.randomUUID(), expectedRevision, ...data }
    busy = true
    error = ''
    render()
    try {
      accept(await client.action('xiangqi_' + name, input))
    } catch (e) {
      fail(e)
      await read()
    } finally {
      busy = false
      render()
    }
  }
  function sync() { void roster(); void read() }
  const stops = [
    client.onAppearanceChanged(appearance),
    client.onMembersChanged(sync),
    client.onConnectionStateChanged(status => { if (status === 'connected') sync() }),
    client.onEvent(e => { if (e.name === 'state.changed') void read() }),
    observePublicUnread(client, count => { unread = count; render() }, fail)
  ]
  appearance(client.appearance)
  render()
  sync()
  return () => {
    active = false
    stops.forEach(stop => stop())
    sidebar.dispose()
    view.unmount()
  }
}
