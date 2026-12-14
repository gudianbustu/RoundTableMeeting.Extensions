import assert from 'node:assert/strict'
import { randomUUID } from 'node:crypto'
import { chromium, expect } from '@playwright/test'

export async function verifyXiangqiBrowser(site, connectAgent) {
  const browser = await chromium.launch({ channel: 'chrome' })
  const errors = []
  const pages = []
  const post = async (page, path, data) => {
    const response = await page.request.post(site + path, { data, headers: { Origin: site } })
    assert.ok(response.ok(), path + ' returned ' + response.status())
    return response.json()
  }
  try {
    for (const username of ['alice', 'bob', 'viewer']) {
      const page = await browser.newPage({ viewport: { width: 1440, height: 900 } })
      pages.push(page)
      page.setDefaultTimeout(12000)
      page.on('pageerror', e => errors.push(e.message))
      await post(page, '/api/auth/login', { username, password: '123456' })
    }
    const room = await post(pages[0], '/api/meetings', {
      name: '象棋观战室', sceneId: 'xiangqi', creationRequestId: randomUUID(),
    })
    for (const [i, displayName] of [[1, '黑方棋手'], [2, '观战棋友']])
      await post(pages[i], '/api/meetings/join', { meetingCode: room.invitation.meetingCode, displayName })
    await Promise.all(pages.map(p => p.goto(site + '/meetings/' + room.meeting.meetingId)))
    const [red, black, viewer] = pages.map(p => p.frameLocator('iframe').last())
    const button = (parent, name) => parent.getByRole('button', { name, exact: true })
    const dot = (frame, position) => frame.locator('.xq-point[data-index="' + position + '"]')
    const play = async (frame, from, to) => {
      await dot(frame, from).click()
      await expect(dot(frame, to)).toHaveClass(/target/)
      await dot(frame, to).click()
    }
    await expect(button(viewer, '开始对局')).toBeDisabled({ timeout: 12000 })
    await pages[0].screenshot({path: '.local/xiangqi-setup.png'})
    await button(red.locator('.xq-seat.red'), '自己入座').click()
    await expect(black.locator('.xq-seat.red')).toContainText('Alice', {ignoreCase: true})
    await button(black.locator('.xq-seat.black'), '自己入座').click()
    await button(viewer, '开始对局').click()
    await expect(dot(viewer, 70)).toBeDisabled()
    await expect(dot(black, 70)).toBeDisabled()
    await dot(red, 70).click()
    await button(red, '对话').click()
    await red.getByPlaceholder('发到公开讨论…').fill('我认输')
    await button(red, '发送').click()
    await expect(red.getByRole('log').getByText('我认输', {exact: true})).toBeVisible()
    await button(red, '关闭右侧面板').click()
    await expect(dot(red, 70)).toHaveAttribute('aria-pressed', 'true')
    await dot(red, 67).click()
    await expect(button(viewer, '炮二平五')).toBeVisible()
    await button(viewer, '初始局面').click()
    await play(black, 7, 24)
    await play(red, 67, 31)
    await play(black, 24, 31)
    await expect(viewer.locator('.xq-score')).toContainText('回看 0 / 4')
    await expect(dot(viewer, 31)).toHaveText('卒')
    await button(viewer, '回到现场').click()
    await expect(dot(viewer, 31)).toHaveText('马')
    await pages[0].screenshot({path: '.local/xiangqi-play.png'})
    await pages[2].setViewportSize({width: 390, height: 844})
    await expect(viewer.locator('.xq-table')).toBeVisible()
    await pages[2].screenshot({path: '.local/xiangqi-mobile.png'})
    await button(red, '悔棋').click()
    await expect(black.locator('.xq-request')).toContainText('炮五进四、马７进５')
    await pages[1].reload()
    await button(black, '同意悔棋').click()
    await expect(red.locator('.xq-score')).toContainText('共 2 着')
    await expect(dot(black, 31)).toHaveText('卒')
    await expect(dot(red, 67)).toHaveText('炮')
    await expect(dot(red, 67)).toBeEnabled()
    await button(black, '求和').click()
    await button(red, '拒绝').click()
    await button(red, '求和').click()
    await button(black, '同意求和').click()
    await expect(viewer.getByText('和棋', {exact: true})).toBeVisible()
    await button(viewer, '返回开局').click()
    await expect(button(red, '开始对局')).toBeDisabled()
    const id = room.meeting.meetingId
    const current = await pages[0].request.get(site + '/api/rooms/' + id + '/scene')
    const { generation } = await current.json()
    const agent = await connectAgent((path, data) => post(pages[0], path, data), id, '执红棋友', generation)
    await red.getByLabel('红方选择 AI').selectOption({value: agent.participantId})
    await expect(black.locator('.xq-seat.red')).toContainText('执红棋友')
    await button(black.locator('.xq-seat.black'), '自己入座').click()
    await button(viewer, '开始对局').click()
    const opening = await agent.next('ActionRequired')
    await agent.scene('move', {...opening.sceneData.action.input, from: 70, to: 67})
    await agent.ack(opening)
    await play(black, 7, 24)
    await expect(button(red, '马８进７')).toBeVisible()
    await agent.leave()
    await expect(black.getByText('本局中止', {exact: true})).toBeVisible()
    await expect(button(viewer, '炮二平五')).toBeVisible()
    assert.deepEqual(errors, [])
    console.log('Chrome: two players, spectator, chat, capture, replay, refresh, undo, draw, reset, AI seat, MCP move and departure passed')
  } catch (e) {
    console.error('Page errors:', errors)
    for (const [i, page] of pages.entries()) {
      await page.screenshot({path: '.local/xiangqi-error-' + i + '.png'}).catch(() => {})
    }
    throw e
  } finally {
    await browser.close()
  }
}
