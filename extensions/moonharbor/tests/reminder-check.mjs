import assert from 'node:assert/strict';
import { getNotification } from '../client/reminder.js';

const room = 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa';
const other = 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb';
const hidden = { activeRoomId: room, visible: false, focused: false };
const shown = { activeRoomId: room, visible: true, focused: true };

const started = { roomId: room, type: 'moonharbor.round.started', data: { roundId: 3 } };
const revealedWrong = { roomId: room, type: 'moonharbor.round.revealed', data: { roundId: 3, correct: false } };
const revealedRight = { roomId: room, type: 'moonharbor.round.revealed', data: { roundId: 3, correct: true } };

assert.equal(await getNotification(started, shown), null, '页面可见且聚焦时不提醒');
assert.equal(await getNotification(revealedWrong, { activeRoomId: room, visible: true, focused: true }), null, '聚焦时不提醒揭晓');
assert.equal(await getNotification({ ...started, roomId: other }, hidden), null, '正在查看别的房间时不提醒');
assert.equal(await getNotification({ ...started, type: 'other' }, hidden), null, '未知事件不提醒');

const n1 = await getNotification(started, hidden);
assert.equal(n1.title, '月港调度室：新局开始');
assert.match(n1.body, /第 3 局已开始/);
assert.doesNotMatch(n1.body, /[「」]/);

const n2 = await getNotification(revealedWrong, { activeRoomId: room, visible: false, focused: true });
assert.equal(n2.title, '月港调度室：本局揭晓');
assert.match(n2.body, /不正确/);
assert.doesNotMatch(n2.body, /[「」]/);

const n3 = await getNotification(revealedRight, hidden);
assert.equal(n3.title, '月港调度室：本局揭晓');
assert.match(n3.body, /完全正确/);

const n4 = await getNotification(started, { activeRoomId: null, visible: false, focused: false });
assert.ok(n4 && n4.title === '月港调度室：新局开始', '未停留在任何房间时仍可看到新局提醒');

console.log('reminder-check: 通过（13 项断言）');
