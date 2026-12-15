/**
 * 月港调度台页面。单文件 ESM，具名导出 mount；不依赖表单提交、Cookie 或本地存储。
 * 所有服务端交互经 client.action：state（只读）、start_round、board_set、board_move、submit，
 * 以及以 chat_ 开头的房间聊天操作。宿主错误正文不直接展示，只显示固定文字。
 * @type {import('../sdk/scene').SceneModule['mount']}
 */
export function mount(root, client) {
  const style = document.createElement('style');
  style.textContent = CSS;
  const panel = document.createElement('section');
  panel.className = 'mh';
  panel.setAttribute('aria-label', '月港调度台');
  root.replaceChildren(style, panel);

  // ---- 外观：颜色取宿主外观，随外观变化更新 ----
  const applyAppearance = (appearance) => {
    const c = appearance.colors;
    const vars = {
      text: c.text, secondary: c.secondary, muted: c.muted, page: c.page, surface: c.surface, subtle: c.subtle,
      border: c.border, primary: c.primary, hover: c.hover, accent: c.accent, success: c.success, warning: c.warning, danger: c.danger
    };
    for (const [k, v] of Object.entries(vars)) panel.style.setProperty('--mh-' + k, v);
    panel.dataset.mode = appearance.mode;
  };
  applyAppearance(client.appearance);

  // ---- 头部 ----
  const heading = document.createElement('h1');
  heading.className = 'mh-title';
  heading.textContent = '月港调度台';
  const phaseLine = document.createElement('p');
  phaseLine.className = 'mh-phase';
  phaseLine.textContent = '正在读取局面…';
  const nextLine = document.createElement('p');
  nextLine.className = 'mh-next';
  nextLine.setAttribute('role', 'status');
  nextLine.setAttribute('aria-live', 'polite');
  const stateRetry = document.createElement('button');
  stateRetry.type = 'button';
  stateRetry.className = 'mh-btn mh-btn-ghost mh-retry';
  stateRetry.textContent = '重试读取局面';
  stateRetry.hidden = true;
  const membersLine = document.createElement('div');
  membersLine.className = 'mh-members';
  membersLine.setAttribute('aria-label', '房间成员');
  membersLine.textContent = '正在读取成员…';

  // ---- 调度板 ----
  const boardSection = document.createElement('section');
  boardSection.className = 'mh-card';
  boardSection.setAttribute('aria-labelledby', 'mh-board-title');
  const boardTitle = document.createElement('h2');
  boardTitle.id = 'mh-board-title';
  boardTitle.textContent = '靠港序列';
  const boardMeta = document.createElement('p');
  boardMeta.className = 'mh-meta';
  const ships = document.createElement('ol');
  ships.className = 'mh-ships';
  ships.setAttribute('aria-label', '靠港序列，从上到下依次靠港');
  const boardHint = document.createElement('p');
  boardHint.className = 'mh-hint';
  boardHint.textContent = '用「上移」「下移」或「移到第几位」调整；键盘可聚焦飞船后按 ↑ / ↓。';
  boardSection.append(boardTitle, boardMeta, ships, boardHint);

  // ---- 线索 / 复盘 ----
  const clueSection = document.createElement('section');
  clueSection.className = 'mh-card';
  clueSection.setAttribute('aria-labelledby', 'mh-clue-title');
  const clueTitle = document.createElement('h2');
  clueTitle.id = 'mh-clue-title';
  clueTitle.textContent = '我的线索';
  const clueBody = document.createElement('div');
  clueBody.className = 'mh-clue-body';
  clueSection.append(clueTitle, clueBody);

  const grid = document.createElement('div');
  grid.className = 'mh-grid';
  grid.append(boardSection, clueSection);

  // ---- 讨论（公屏） ----
  const chat = document.createElement('section');
  chat.className = 'mh-card';
  chat.setAttribute('aria-labelledby', 'mh-chat-title');
  const chatTitle = document.createElement('h2');
  chatTitle.id = 'mh-chat-title';
  chatTitle.textContent = '公屏讨论';
  const earlier = document.createElement('button');
  earlier.type = 'button';
  earlier.className = 'mh-btn mh-btn-ghost';
  earlier.textContent = '读取更早的消息';
  const list = document.createElement('ol');
  list.className = 'mh-msgs';
  list.setAttribute('aria-label', '公屏消息');
  const readStatus = statusLine('读取状态');
  const chatRetry = document.createElement('button');
  chatRetry.type = 'button';
  chatRetry.className = 'mh-btn mh-btn-ghost mh-retry';
  chatRetry.textContent = '重试读取公屏';
  chatRetry.hidden = true;
  const sendStatus = statusLine('发送状态');
  const composer = document.createElement('div');
  composer.className = 'mh-composer';
  const input = document.createElement('input');
  input.type = 'text';
  input.placeholder = '输入公屏消息';
  input.setAttribute('aria-label', '公屏消息');
  const send = document.createElement('button');
  send.type = 'button';
  send.className = 'mh-btn mh-btn-primary';
  send.textContent = '发送';
  composer.append(input, send);
  chat.append(chatTitle, earlier, list, readStatus, chatRetry, sendStatus, composer);

  // ---- 操作区 ----
  const actions = document.createElement('footer');
  actions.className = 'mh-actions';
  const actionStatus = statusLine('操作状态');
  const start = document.createElement('button');
  start.type = 'button';
  start.className = 'mh-btn mh-btn-primary';
  start.textContent = '开始新局';
  const submit = document.createElement('button');
  submit.type = 'button';
  submit.className = 'mh-btn mh-btn-danger';
  submit.textContent = '提交靠港序列';
  actions.append(start, submit, actionStatus);

  const rules = document.createElement('details');
  rules.className = 'mh-rules';
  rules.innerHTML = '<summary>规则与离会说明</summary><ul>' + [
    '所有人看到同一块调度板，但每条线索只属于一位成员。合并全部线索后靠港顺序只有一个解。',
    '是否分享线索、分享多少、何时提交，由每位成员自行决定。程序不会替任何人发言或判断。',
    '进行中没有任何正确性提示；一局只能提交一次，提交后立即揭晓并给出逐条复盘。',
    '开局后才加入的成员是本局见习：可以看板、讨论、改板，但不能提交；下一局获得线索。',
    '离会后重新加入仍是原成员，线索保留；被房主移出后不再是成员。'
  ].map((t) => '<li>' + t + '</li>').join('') + '</ul>';

  panel.append(heading, phaseLine, nextLine, stateRetry, membersLine, grid, chat, actions, rules);

  function statusLine(label) {
    const p = document.createElement('p');
    p.className = 'mh-status';
    p.setAttribute('role', 'status');
    p.setAttribute('aria-label', label);
    return p;
  }

  const setText = (el, text) => { if (el.textContent !== text) el.textContent = text; };
  const uuid = () => crypto.randomUUID();

  // ---- 局面状态 ----
  let state = null;
  let stateLoadFailed = false;
  let active = true;
  let reading = false;
  let readAgain = false;
  let editing = false;
  let armed = false;
  let armedSig = '';
  let lastBoardSig = '';
  let refreshWanted = 0;
  let refreshLoop = null;
  let pendingBoardFocus = null;
  let focusLeftBoard = false;
  const ownerDoc = root.ownerDocument || document;
  const stops = [];

  const phaseRank = (phase) => (phase === 'revealed' ? 2 : phase === 'playing' ? 1 : phase === 'lobby' ? 0 : -1);
  const visibleBoardSig = () =>
    state && state.board && state.you
      ? [state.you.participantId, state.roundId, state.phase, state.board.version, state.board.order.join(',')].join('|')
      : '';

  function stateRank(value) {
    if (!value || typeof value !== 'object') return [-1, -1, -1];
    const roundId = Number.isInteger(value.roundId) && value.roundId > 0 ? value.roundId : 0;
    const version = value.board && Number.isInteger(value.board.version) ? value.board.version : 0;
    return [roundId, phaseRank(value.phase), version];
  }

  function isStaleState(next, current) {
    if (!current) return false;
    if (!next || typeof next !== 'object' || !next.you) return true;
    if (!current.you || current.you.participantId !== next.you.participantId) return false;
    const a = stateRank(next);
    const b = stateRank(current);
    if (a[0] !== b[0]) return a[0] < b[0];
    if (a[1] !== b[1]) return a[1] < b[1];
    if (a[2] !== b[2]) return a[2] < b[2];
    return false;
  }

  function applyState(next) {
    if (!active || !next || typeof next !== 'object' || !next.you) return false;
    if (isStaleState(next, state)) return false;
    state = next;
    stateLoadFailed = false;
    render();
    return true;
  }

  function receiptFresh(action, body, result, visible, participantId) {
    if (!result || typeof result !== 'object' || !visible || !visible.you || !visible.you.participantId) return false;
    if (visible.you.participantId !== participantId) return false;
    if (action === 'start_round') {
      if (!Number.isInteger(body.expectedRoundId) || result.roundId !== body.expectedRoundId + 1) return false;
      return result.phase === 'playing' && visible.roundId === result.roundId &&
        visible.phase === 'playing' && !!visible.board && !!result.board &&
        visible.board.version === result.board.version &&
        Array.isArray(result.board.order) && Array.isArray(visible.board.order) &&
        visible.board.order.join(',') === result.board.order.join(',');
    }
    if (action === 'board_set' || action === 'board_move') {
      if (body.roundId !== result.roundId || !result.board || !visible.board) return false;
      if (visible.roundId !== result.roundId || visible.phase !== 'playing') return false;
      if (visible.board.version !== result.board.version) return false;
      return result.board.version > body.expectedVersion &&
        Array.isArray(result.board.order) && Array.isArray(visible.board.order) &&
        visible.board.order.length === result.board.order.length &&
        visible.board.order.join(',') === result.board.order.join(',');
    }
    if (action === 'submit') {
      if (body.roundId !== result.roundId || !result.review || !visible.review) return false;
      return visible.roundId === result.roundId && visible.phase === 'revealed' && visible.review.roundId === result.roundId;
    }
    return false;
  }

  const phaseText = () => {
    if (!state) return stateLoadFailed ? '局面读取失败' : '正在读取局面…';
    const round = state.roundId ? '第 ' + state.roundId + ' 局 · ' : '';
    return round + ({ lobby: '等待开局', playing: '进行中', revealed: '已揭晓' }[state.phase] || '');
  };

  const explain = (error, refreshed = true) => {
    const text = String(error && error.message ? error.message : '');
    if (text.includes('board_conflict')) return refreshed
      ? '调度板已被其他人更新，已为你刷新。请确认后再调整。'
      : '调度板已被其他人更新，但读取最新局面失败，请点击「重试读取局面」后再调整。';
    if (text.includes('stale_round') || text.includes('round_over')) return refreshed
      ? '本局已结束，已为你刷新到最新局面。'
      : '本局已结束，但读取最新局面失败，请点击「重试读取局面」查看最新局面。';
    if (text.includes('observer')) return '你是本局见习，不能提交；下一局开始后可以提交。';
    if (text.includes('not_member')) return '你已离会，重新加入后才能操作。';
    if (text.includes('not_creator')) return '只有在会房主可以开始新局。';
    if (text.includes('round_in_progress')) return '本局仍在进行，揭晓后才能开始下一局。';
    if (text.includes('request_reused')) return '这次请求与之前的重复，请重新操作。';
    if (text.includes('invalid_')) return refreshed ? '操作参数无效，请刷新后重试。' : '操作参数无效，且读取最新局面失败，请点击「重试读取局面」后再试。';
    return refreshed ? '操作没有成功，请刷新后再试。' : '操作没有成功，且读取最新局面失败，请点击「重试读取局面」后再试。';
  };

  function hideStateRetry() {
    stateRetry.hidden = true;
    stateRetry.disabled = false;
  }

  function showStateRetry() {
    if (!active) return;
    stateRetry.hidden = false;
    stateRetry.disabled = false;
  }

  function failStateRefresh() {
    if (!active) return;
    showStateRetry();
    if (!state) {
      stateLoadFailed = true;
      setText(phaseLine, '局面读取失败');
      membersLine.textContent = '成员未加载';
    }
    setText(nextLine, '读取局面失败，请点击「重试读取局面」。');
    if (armed) {
      disarm();
      setText(actionStatus, '读取最新局面失败，提交确认已取消；请重试读取后再确认提交。');
    }
  }

  async function refresh() {
    if (!active) return false;
    refreshWanted++;
    if (!refreshLoop) {
      refreshLoop = (async () => {
        let appliedWanted = 0;
        let ok = false;
        try {
          while (active) {
            const wanted = refreshWanted;
            if (wanted <= appliedWanted) break;
            try {
              const next = await client.action('state', {});
              if (!active) return false;
              if (wanted !== refreshWanted) continue;
              if (!applyState(next)) throw new Error('state_rejected');
              appliedWanted = wanted;
              ok = true;
              hideStateRetry();
            } catch {
              if (!active) return false;
              appliedWanted = wanted;
              ok = false;
              failStateRefresh();
            }
          }
        } finally {
          // 在循环自身结束同步清空句柄：避免旧循环已退出、finally 微任务尚未执行时
          // 新 refresh 调用误复用已结束的 Promise 而漏取最新状态。
          refreshLoop = null;
        }
        return ok && active;
      })();
    }
    return refreshLoop;
  }

  stateRetry.addEventListener('click', async () => {
    if (!active) return;
    stateRetry.disabled = true;
    const ok = await refresh();
    if (!active) return;
    if (ok && actionStatus.textContent.includes('读取最新局面失败')) setText(actionStatus, '已读取最新局面。');
  });

  // ---- 渲染 ----
  function render() {
    if (!active || !state) return;
    setText(phaseLine, phaseText());
    setText(nextLine, state.next || '');
    renderBoard();
    renderClues();
    renderActions();
    renderMembers();
    if (armed) {
      if (!state.you.canSubmit || state.phase !== 'playing' || !state.board || visibleBoardSig() !== armedSig) {
        disarm();
        setText(actionStatus, '调度板已更新，请确认最新序列后再提交。');
      }
    }
  }

  function renderMembers() {
    const rows = state.members || [];
    const label = document.createElement('span');
    label.className = 'mh-members-label';
    label.textContent = '房间成员';
    const items = rows.map((m) => {
      const item = document.createElement('span');
      item.className = 'mh-member';
      const name = document.createElement('strong');
      name.textContent = m.displayName || '成员';
      const role = m.role === 'formal' ? '正局' : m.role === 'observer' ? '见习' : m.role === 'left' ? '已离会' : '成员';
      const tags = [];
      if (m.participantId === state.you.participantId) tags.push('你');
      if (m.type === 'agent') tags.push('Agent');
      tags.push(role);
      if (state.phase !== 'lobby' && m.membershipState === 'joined') tags.push('线索 ' + (m.clueCount ?? 0));
      item.append(name, document.createTextNode('（' + tags.join(' · ') + '）'));
      return item;
    });
    membersLine.replaceChildren(label, ...items);
    if (!rows.length) membersLine.append(document.createTextNode('暂无成员'));
  }

  function captureBoardFocus() {
    const el = ownerDoc.activeElement;
    if (!el || !el.closest) return null;
    const row = el.closest('.mh-ship');
    if (!row || !ships.contains(row)) return null;
    return { shipId: row.dataset.focus, op: el.dataset && el.dataset.op ? el.dataset.op : '' };
  }

  function restorePendingBoardFocus() {
    if (!active || !pendingBoardFocus) return;
    if (focusLeftBoard) { pendingBoardFocus = null; return; }
    const current = ownerDoc.activeElement;
    if (current && current !== ownerDoc.body) {
      const currentRow = current.closest ? current.closest('.mh-ship') : null;
      if (!currentRow || !ships.contains(currentRow) ||
          String(currentRow.dataset.focus) !== String(pendingBoardFocus.shipId)) {
        pendingBoardFocus = null;
        return;
      }
    }
    const { shipId, op } = pendingBoardFocus;
    const row = [...ships.querySelectorAll('.mh-ship')].find((r) => r.dataset.focus === String(shipId));
    if (!row) { pendingBoardFocus = null; return; }
    const target = op ? row.querySelector('[data-op="' + op + '"]') : row;
    if (!target) { pendingBoardFocus = null; return; }
    if (target.disabled) {
      if (editing) return; // 处理中暂时禁用先保留意图，忙碌结束后重试
      // 忙碌结束仍不可聚焦（如已到边界）：退到同一船行并清掉意图
      row.focus({ preventScroll: true });
      pendingBoardFocus = null;
      return;
    }
    target.focus({ preventScroll: true });
    pendingBoardFocus = null;
  }

  function noteFocusOutsideBoard(event) {
    const target = event.target;
    const row = target && target.closest ? target.closest('.mh-ship') : null;
    if (!row || !ships.contains(row) ||
        (pendingBoardFocus && String(row.dataset.focus) !== String(pendingBoardFocus.shipId))) {
      focusLeftBoard = true;
      pendingBoardFocus = null;
    }
  }

  function renderBoard() {
    const round = state.board;
    const shipsList = state.ships || [];
    if (!round || !shipsList.length) {
      ships.replaceChildren();
      lastBoardSig = '';
      pendingBoardFocus = null;
      setText(boardMeta, state.phase === 'revealed' ? '本局已揭晓，序列已冻结在复盘里。' : '开局后这里显示全队共享的调度板。');
      return;
    }
    const names = new Map(shipsList.map((s) => [s.id, s.name]));
    const editor = round.lastEditor ? '最近修改：' + round.lastEditor.displayName : '尚未修改';
    setText(boardMeta, '版本 ' + round.version + ' · ' + editor);
    const sig = state.roundId + '|' + round.version + '|' + state.phase + '|' + round.order.join(',') + '|' + (state.you.canEdit ? 1 : 0);
    if (sig === lastBoardSig) return;
    lastBoardSig = sig;
    const currentFocus = captureBoardFocus();
    if (currentFocus) {
      pendingBoardFocus = currentFocus;
      focusLeftBoard = false;
    }
    ships.replaceChildren(...round.order.map((shipId, index) => {
      const item = document.createElement('li');
      item.className = 'mh-ship';
      item.tabIndex = 0;
      item.dataset.focus = String(shipId);
      item.setAttribute('aria-label', '第 ' + (index + 1) + ' 位 ' + names.get(shipId));
      const pos = document.createElement('span');
      pos.className = 'mh-pos';
      pos.textContent = String(index + 1);
      const name = document.createElement('span');
      name.className = 'mh-name';
      name.textContent = names.get(shipId) || ('飞船 ' + shipId);
      const ops = document.createElement('span');
      ops.className = 'mh-ops';
      const up = moveButton('↑ 上移', 'up', shipId, names, index > 0);
      const down = moveButton('↓ 下移', 'down', shipId, names, index < round.order.length - 1);
      const toLabel = document.createElement('label');
      toLabel.className = 'mh-to';
      toLabel.append('移到第 ');
      const select = document.createElement('select');
      select.dataset.op = 'to';
      select.setAttribute('aria-label', (names.get(shipId) || '') + ' 移到第几位');
      for (let i = 1; i <= round.order.length; i++) {
        const option = document.createElement('option');
        option.value = String(i);
        option.textContent = String(i);
        if (i === index + 1) option.selected = true;
        select.append(option);
      }
      select.disabled = !state.you.canEdit || editing;
      select.addEventListener('change', () => {
        const target = Number(select.value) - 1;
        select.value = String(index + 1);
        if (target === index) return;
        move(shipId, { toPosition: target + 1 });
      });
      toLabel.append(select, ' 位');
      ops.append(up, down, toLabel);
      item.append(pos, name, ops);
      const onKey = (event) => {
        if (event.key === 'ArrowUp' && index > 0) { event.preventDefault(); move(shipId, { direction: 'up' }); }
        else if (event.key === 'ArrowDown' && index < round.order.length - 1) { event.preventDefault(); move(shipId, { direction: 'down' }); }
      };
      item.addEventListener('keydown', onKey);
      return item;
    }));
    // 重建后把焦点还给同一艘飞船的同类控件，键盘操作不中断；用户已移走焦点时不抢回。
    restorePendingBoardFocus();
  }

  function moveButton(label, direction, shipId, names, enabled) {
    const button = document.createElement('button');
    button.type = 'button';
    button.className = 'mh-btn mh-btn-ghost';
    button.dataset.op = direction;
    button.textContent = label;
    button.setAttribute('aria-label', (names.get(shipId) || '') + ' ' + (direction === 'up' ? '上移一位' : '下移一位'));
    button.disabled = !enabled || !state.you.canEdit || editing;
    button.addEventListener('click', () => move(shipId, { direction }));
    return button;
  }

  function renderClues() {
    const role = state.you.role;
    if (state.phase === 'revealed' && state.review) {
      const r = state.review;
      clueTitle.textContent = '本局复盘';
      const result = document.createElement('p');
      result.className = 'mh-result ' + (r.correct ? 'mh-ok' : 'mh-bad');
      result.setAttribute('role', 'status');
      result.textContent = r.correct ? '结果：完全正确！' : '结果：不正确。';
      const summary = document.createElement('p');
      summary.className = 'mh-meta';
      summary.textContent = '由 ' + r.submittedBy.displayName + ' 提交。真实顺序：' + r.truth.join(' → ');
      const table = document.createElement('table');
      table.className = 'mh-checks';
      table.innerHTML = '<thead><tr><th>线索</th><th>持有人</th><th>提交序列是否满足</th></tr></thead>';
      const body = document.createElement('tbody');
      for (const c of r.checks) {
        const tr = document.createElement('tr');
        const td1 = document.createElement('td'); td1.textContent = c.text;
        const td2 = document.createElement('td'); td2.textContent = c.holder.displayName;
        const td3 = document.createElement('td'); td3.textContent = c.satisfied ? '满足' : '不满足';
        td3.className = c.satisfied ? 'mh-ok' : 'mh-bad';
        tr.append(td1, td2, td3);
        body.append(tr);
      }
      table.append(body);
      const submitted = document.createElement('p');
      submitted.className = 'mh-meta';
      submitted.textContent = '提交的序列：' + r.submitted.join(' → ');
      clueBody.replaceChildren(result, summary, submitted, table);
      return;
    }
    clueTitle.textContent = '我的线索';
    if (state.phase === 'lobby') {
      const p = document.createElement('p');
      p.className = 'mh-hint';
      p.textContent = role === 'left' ? '你已离会，重新加入后可以继续。' : '开局后这里会显示只属于你的私密线索。';
      clueBody.replaceChildren(p);
      return;
    }
    const note = document.createElement('p');
    note.className = 'mh-hint';
    const clues = state.clues || [];
    if (role === 'observer') {
      note.textContent = '你是本局见习：本局没有你的线索。可以看板、讨论并调整调度板，但不能提交；下一局你会获得线索。';
      clueBody.replaceChildren(note);
      return;
    }
    if (role === 'left') {
      note.textContent = '你已离会。重新加入后原有线索仍属于你。';
      clueBody.replaceChildren(note);
      return;
    }
    note.textContent = '只属于你，其他人看不到。是否分享、分享多少，由你决定。';
    const ol = document.createElement('ol');
    ol.className = 'mh-clues';
    ol.setAttribute('aria-label', '我的线索');
    for (const c of clues) {
      const li = document.createElement('li');
      li.textContent = c.text;
      ol.append(li);
    }
    if (!clues.length) {
      const li = document.createElement('li');
      li.className = 'mh-hint';
      li.textContent = '本局没有分配给你的线索。';
      ol.append(li);
    }
    clueBody.replaceChildren(note, ol);
  }

  function renderActions() {
    const you = state.you;
    start.hidden = !you.canStart;
    submit.hidden = !you.canSubmit;
    start.disabled = editing;
    submit.disabled = editing;
    if (!you.canSubmit) disarm();
  }

  function disarm() {
    armed = false;
    armedSig = '';
    submit.textContent = '提交靠港序列';
    submit.classList.remove('mh-armed');
  }

  // ---- 操作 ----
  async function run(action, body, okText) {
    if (!state || editing || !active) return;
    const participantId = state.you.participantId;
    if (action !== 'submit') disarm();
    editing = true;
    setBusy(true);
    try {
      const result = await client.action(action, body);
      if (!active) return;
      // 回执绝不直接覆写 state.board：先读取权威状态，再只把仍匹配可见局号/版本的提示显示出来。
      const refreshed = await refresh();
      if (!active) return;
      if (!refreshed) {
        setText(actionStatus, '操作已完成，但读取最新局面失败；请点击「重试读取局面」确认结果。');
        return;
      }
      if (receiptFresh(action, body, result, state, participantId)) setText(actionStatus, okText(result));
    } catch (error) {
      if (!active) return;
      const refreshed = await refresh();
      if (!active) return;
      setText(actionStatus, explain(error, refreshed));
    } finally {
      editing = false;
      if (active) {
        setBusy(false);
        restorePendingBoardFocus();
      }
    }
  }

  function setBusy(busy) {
    const order = state && state.board && Array.isArray(state.board.order) ? state.board.order : [];
    for (const row of ships.querySelectorAll('.mh-ship')) {
      const shipId = Number(row.dataset.focus);
      const index = order.indexOf(shipId);
      for (const b of row.querySelectorAll('button')) {
        const op = b.dataset.op;
        const edgeOk = op === 'up' ? index > 0 : op === 'down' ? index >= 0 && index < order.length - 1 : true;
        b.disabled = busy || !state.you.canEdit || !edgeOk;
      }
      for (const s of row.querySelectorAll('select')) s.disabled = busy || !state.you.canEdit;
    }
    start.disabled = busy;
    submit.disabled = busy;
  }

  function move(shipId, params) {
    if (!state || !state.board) return;
    const focus = captureBoardFocus();
    if (focus) {
      pendingBoardFocus = focus;
      focusLeftBoard = false;
    }
    void run('board_move', {
      roundId: state.roundId, expectedVersion: state.board.version, shipId, ...params, requestId: uuid()
    }, (r) => '调度板已更新到版本 ' + r.board.version + '。');
  }

  start.addEventListener('click', () => {
    if (!state || !state.you.canStart || editing || !active) return;
    const expectedRoundId = Number.isInteger(state.roundId) ? state.roundId : 0;
    void run('start_round', { expectedRoundId, requestId: uuid() }, () => '新局已开始，线索已分给当前在会成员。');
  });
  submit.addEventListener('click', () => {
    if (!state || !state.you.canSubmit || !state.board || editing || !active) return;
    if (!armed) {
      armed = true;
      armedSig = visibleBoardSig();
      submit.textContent = '确认提交？再点一次';
      submit.classList.add('mh-armed');
      setText(actionStatus, '提交后本局立即揭晓，不能再修改调度板。');
      return;
    }
    if (state.phase !== 'playing' || !state.you.canSubmit || visibleBoardSig() !== armedSig) {
      disarm();
      setText(actionStatus, '调度板已更新，请确认最新序列后再提交。');
      return;
    }
    const targetRoundId = state.roundId;
    const targetVersion = state.board.version;
    disarm();
    void run('submit', {
      roundId: targetRoundId, expectedVersion: targetVersion, requestId: uuid()
    }, (r) => (r.review && r.review.correct ? '本局已揭晓：完全正确！' : '本局已揭晓：不正确，请看复盘。'));
  });

  // ---- 公屏讨论：分页读取、去重、按钮或回车发送、输入法组词不发送 ----
  const messages = new Map();
  let oldest;
  let newest;
  let hasEarlier = false;
  let loading = false;
  let loadAgain = false;
  let sending = false;
  let pending;
  let chatRetryMode = 'refresh';

  const hideChatRetry = () => {
    chatRetry.hidden = true;
    chatRetry.disabled = false;
  };
  const showChatRetry = (mode) => {
    if (!active) return;
    chatRetryMode = mode;
    chatRetry.textContent = mode === 'earlier' ? '重试读取更早的消息' : '重试读取公屏';
    chatRetry.hidden = false;
    chatRetry.disabled = false;
    setText(readStatus, mode === 'earlier' ? '读取更早消息失败，请点击重试。' : '读取公屏失败，请点击重试。');
  };
  chatRetry.addEventListener('click', () => {
    if (!active || loading) return;
    chatRetry.disabled = true;
    if (chatRetryMode === 'earlier' && oldest) void loadEarlier();
    else void loadChat();
  });

  const isPublicText = (m) => m.visibility === 'public' && m.recipient === null && typeof m.content === 'string' && m.content.trim() !== '';
  const renderMessages = () => {
    if (!active) return;
    const rows = [...messages.values()].sort((a, b) => a.sequence - b.sequence);
    list.replaceChildren(...rows.map((m) => {
      const li = document.createElement('li');
      const author = document.createElement('strong');
      author.textContent = m.authorKind === 'system' ? '系统' : m.authorDisplayName;
      li.append(author, document.createTextNode('：' + m.content));
      return li;
    }));
    earlier.disabled = !hasEarlier || loading;
  };
  const receive = (rows) => {
    for (const row of rows) if (isPublicText(row)) messages.set(row.id, row);
  };
  async function loadChat() {
    if (!active) return;
    if (loading) { loadAgain = true; return; }
    loading = true;
    earlier.disabled = true;
    hideChatRetry();
    try {
      while (active) {
        loadAgain = false;
        let first = !newest;
        let more = true;
        let failed = false;
        while (active && more) {
          try {
            const page = await client.action('chat_historyPage', first ? {} : { after: newest });
            if (!active) return;
            more = !first && page.hasMore && page.items.length > 0;
            if (!oldest) {
              oldest = page.items[0]?.id;
              hasEarlier = page.hasMore;
            }
            receive(page.items);
            newest = page.items.at(-1)?.id ?? newest;
            first = false;
          } catch {
            if (active) failed = true;
            break;
          }
        }
        if (!active) return;
        if (failed) {
          showChatRetry('refresh');
          if (!loadAgain) break;
          hideChatRetry();
          continue;
        }
        setText(readStatus, '');
        hideChatRetry();
        if (!loadAgain) break;
      }
    } finally {
      loading = false;
      if (active) renderMessages();
    }
  }
  async function loadEarlier() {
    if (!active || !oldest || loading) return;
    loading = true;
    earlier.disabled = true;
    hideChatRetry();
    try {
      const page = await client.action('chat_historyPage', { before: oldest });
      if (!active) return;
      oldest = page.items[0]?.id ?? oldest;
      hasEarlier = page.hasMore;
      receive(page.items);
      setText(readStatus, '');
      hideChatRetry();
    } catch {
      if (active) showChatRetry('earlier');
    } finally {
      loading = false;
      if (active) renderMessages();
    }
    if (loadAgain) {
      loadAgain = false;
      void loadChat();
    }
  }
  async function submitChat() {
    if (sending || !active) return;
    const content = input.value.normalize('NFC').trim();
    if (!content) return;
    if (!pending || pending.content !== content) pending = { submissionId: uuid(), content };
    const attempt = pending;
    sending = true;
    send.disabled = true;
    setText(sendStatus, '发送中…');
    try {
      const message = await client.action('chat_send', { submissionId: attempt.submissionId, content: attempt.content });
      if (!active) return;
      receive([message]);
      pending = undefined;
      if (input.value.normalize('NFC').trim() === attempt.content) input.value = '';
      setText(sendStatus, '已发送');
      renderMessages();
      void loadChat();
    } catch {
      if (active) setText(sendStatus, '发送失败，原文重试会复用同一标识。');
    } finally {
      sending = false;
      if (active) { send.disabled = false; input.focus(); }
    }
  }
  send.addEventListener('click', () => void submitChat());
  let composing = false;
  input.addEventListener('compositionstart', () => { composing = true; });
  input.addEventListener('compositionend', () => { composing = false; });
  input.addEventListener('keydown', (event) => {
    if (event.key === 'Enter' && !event.isComposing && !composing && event.keyCode !== 229 && !send.disabled) void submitChat();
  });
  earlier.addEventListener('click', () => void loadEarlier());

  // ---- 订阅 ----
  stops.push(client.onEvent((event) => {
    if (event.name === 'message.appended') { void loadChat(); return; }
    if (event.name === 'moonharbor.changed' || event.name === 'roundtable.member-task') void refresh();
  }));
  stops.push(client.onMembersChanged(() => void refresh()));
  let initial = true;
  stops.push(client.onConnectionStateChanged((s) => {
    const first = initial; initial = false;
    if (!first && s === 'connected') { void refresh(); void loadChat(); }
  }));
  stops.push(client.onAppearanceChanged(applyAppearance));
  ownerDoc.addEventListener('focusin', noteFocusOutsideBoard);
  ownerDoc.addEventListener('pointerdown', noteFocusOutsideBoard, true);

  void refresh();
  void loadChat();
  return () => {
    if (!active) return;
    stops.forEach((stop) => stop());
    ownerDoc.removeEventListener('focusin', noteFocusOutsideBoard);
    ownerDoc.removeEventListener('pointerdown', noteFocusOutsideBoard, true);
    pendingBoardFocus = null;
    disarm();
    active = false;
    root.replaceChildren();
  };
}

const CSS = `
.mh { --mh-text: #1b1f27; --mh-secondary: #4a5262; --mh-muted: #7a8296; --mh-page: #f6f7fb; --mh-surface: #ffffff; --mh-subtle: #eef1f7; --mh-border: #d9dee9; --mh-primary: #2f5af0; --mh-hover: #e8edff; --mh-accent: #2f5af0; --mh-success: #1f8f5f; --mh-warning: #b7791f; --mh-danger: #c0392b;
  display: flex; flex-direction: column; gap: 1rem; margin: 0 auto; padding: 1rem; max-width: 72rem; box-sizing: border-box;
  font: 16px/1.55 system-ui, -apple-system, "Segoe UI", "PingFang SC", "Microsoft YaHei", sans-serif; color: var(--mh-text); }
.mh[data-mode="dark"] { color-scheme: dark; }
.mh * { box-sizing: border-box; }
.mh-title { margin: 0; font-size: 1.5rem; font-weight: 700; letter-spacing: .02em; }
.mh-phase { margin: 0; color: var(--mh-secondary); font-weight: 600; }
.mh-next { margin: 0; padding: .6rem .8rem; border-left: 4px solid var(--mh-accent); background: var(--mh-subtle); border-radius: .4rem; }
.mh-grid { display: grid; grid-template-columns: minmax(0, 1.3fr) minmax(0, 1fr); gap: 1rem; align-items: start; }
.mh-card { background: var(--mh-surface); border: 1px solid var(--mh-border); border-radius: .75rem; padding: 1rem; }
.mh-members { display: flex; flex-wrap: wrap; align-items: center; gap: .35rem .75rem; padding: .55rem .8rem; border: 1px solid var(--mh-border); border-radius: .6rem; background: var(--mh-surface); color: var(--mh-secondary); font-size: .92rem; }
.mh-members-label { font-weight: 600; color: var(--mh-text); }
.mh-member strong { color: var(--mh-text); }
.mh-card h2 { margin: 0 0 .5rem; font-size: 1.15rem; }
.mh-meta { margin: 0 0 .6rem; color: var(--mh-secondary); font-size: .95rem; }
.mh-hint { margin: .4rem 0 0; color: var(--mh-muted); font-size: .9rem; }
.mh-ships { margin: 0; padding: 0; list-style: none; display: flex; flex-direction: column; gap: .5rem; }
.mh-ship { display: grid; grid-template-columns: 2.2rem minmax(6rem, 1fr) auto; align-items: center; gap: .6rem; padding: .5rem .6rem; border: 1px solid var(--mh-border); border-radius: .6rem; background: var(--mh-subtle); }
.mh-ship:focus-visible { outline: 3px solid var(--mh-accent); outline-offset: 2px; }
.mh-pos { display: inline-grid; place-items: center; width: 2.2rem; height: 2.2rem; border-radius: 50%; background: var(--mh-primary); color: #fff; font-weight: 700; }
.mh-name { font-size: 1.1rem; font-weight: 600; overflow-wrap: anywhere; }
.mh-ops { display: flex; flex-wrap: wrap; gap: .4rem; align-items: center; justify-content: flex-end; }
.mh-btn { min-height: 44px; padding: .45rem .8rem; border-radius: .5rem; border: 1px solid var(--mh-border); background: var(--mh-surface); color: var(--mh-text); font: inherit; cursor: pointer; }
.mh-btn:hover:not(:disabled) { background: var(--mh-hover); }
.mh-btn:focus-visible { outline: 3px solid var(--mh-accent); outline-offset: 2px; }
.mh-btn:disabled { opacity: .45; cursor: not-allowed; }
.mh-btn-primary { background: var(--mh-primary); color: #fff; border-color: var(--mh-primary); }
.mh-btn-danger { background: var(--mh-danger); color: #fff; border-color: var(--mh-danger); }
.mh-armed { background: var(--mh-warning); border-color: var(--mh-warning); }
.mh-to { display: inline-flex; align-items: center; gap: .3rem; font-size: .95rem; color: var(--mh-secondary); }
.mh-to select { min-height: 44px; font: inherit; padding: .3rem .4rem; border-radius: .5rem; border: 1px solid var(--mh-border); background: var(--mh-surface); color: var(--mh-text); }
.mh-clues { margin: 0; padding-left: 1.4rem; display: flex; flex-direction: column; gap: .5rem; font-size: 1.05rem; }
.mh-result { margin: 0 0 .5rem; font-size: 1.2rem; font-weight: 700; }
.mh-ok { color: var(--mh-success); }
.mh-bad { color: var(--mh-danger); }
.mh-checks { width: 100%; border-collapse: collapse; font-size: .95rem; margin-top: .5rem; }
.mh-checks th, .mh-checks td { text-align: left; padding: .4rem .5rem; border-bottom: 1px solid var(--mh-border); vertical-align: top; }
.mh-msgs { margin: 0; padding-left: 1.4rem; display: flex; flex-direction: column; gap: .35rem; max-height: 18rem; overflow-y: auto; overflow-wrap: anywhere; }
.mh-status { margin: .3rem 0 0; min-height: 1.5em; color: var(--mh-secondary); font-size: .95rem; }
.mh-composer { display: flex; gap: .5rem; margin-top: .5rem; }
.mh-composer input { flex: 1; min-height: 44px; padding: .4rem .6rem; border-radius: .5rem; border: 1px solid var(--mh-border); background: var(--mh-surface); color: var(--mh-text); font: inherit; }
.mh-actions { display: flex; flex-wrap: wrap; gap: .75rem; align-items: center; }
.mh-rules { color: var(--mh-secondary); font-size: .95rem; }
.mh-rules summary { cursor: pointer; min-height: 44px; display: flex; align-items: center; }
.mh-rules ul { margin: .3rem 0 0; padding-left: 1.2rem; }
.mh-retry { align-self: flex-start; }
.mh [hidden] { display: none !important; }
@media (max-width: 720px) {
  .mh { padding: .75rem; }
  .mh-grid { grid-template-columns: 1fr; }
  .mh-ship { grid-template-columns: 2rem minmax(4rem, 1fr); }
  .mh-ops { grid-column: 1 / -1; justify-content: flex-start; }
}
`;
