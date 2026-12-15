/**
 * 月港调度室的提醒规则：页面未显示或未聚焦时，新局开始与揭晓提醒成员查看。
 * @type {import('../sdk/scene').SceneReminderRule<{ roundId?: number, correct?: boolean }>}
 */
export async function getNotification(event, page) {
  if (page.activeRoomId && page.activeRoomId !== event.roomId) return null;
  if (page.visible && page.focused) return null;
  if (event.type === 'moonharbor.round.started') return { title: '月港调度室：新局开始', body: '第 ' + (event.data && event.data.roundId) + ' 局已开始，去查看只属于你的线索。' };
  if (event.type === 'moonharbor.round.revealed') return { title: '月港调度室：本局揭晓', body: event.data && event.data.correct ? '团队提交完全正确。' : '团队提交不正确，查看逐条复盘。' };
  return null;
}
