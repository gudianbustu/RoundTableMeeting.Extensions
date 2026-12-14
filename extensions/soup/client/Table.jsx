import { useState, useRef, useEffect } from 'react'
import night from './night.svg?inline'

function Setup({s, can, send, name}) {
  const [title,setTitle] = useState(s.title)
  const [story,setStory] = useState(s.story)
  const [truth,setTruth] = useState(s.secret?.truth ?? '')
  const [preview,setPreview] = useState(false)
  const saved = title === s.title && story === s.story && truth === s.secret?.truth
  return <div className="columns">
    <section>
      <h2>准备谜题</h2>
      {can('prepare') ? <>
        {preview ? <><h3>{title}</h3><p>{story}</p></> : <>
          <label>标题<input value={title} onChange={e=>setTitle(e.target.value)} /></label>
          <label>汤面<textarea value={story} onChange={e=>setStory(e.target.value)} /></label>
          <label>汤底 · 仅主持人可见<textarea value={truth} onChange={e=>setTruth(e.target.value)} /></label>
        </>}
        <div className="bar">
          <button onClick={()=>setPreview(!preview)}>{preview?'返回出题':'玩家预览'}</button>
          <button disabled={saved || !title.trim() || !story.trim() || !truth.trim()}
            onClick={()=>send('prepare',{title,story,truth})}>{saved?'已保存':'保存题目'}</button>
          <button className="primary" disabled={!saved || !can('start')} onClick={()=>send('start')}>开始推理</button>
        </div>
      </> : <>
        <p>{s.host ? '主持人正在准备谜题。开局后，大家将看到同一个汤面。' : '主持人掌握故事的真相，其他人通过提问还原故事。'}</p>
        {can('host') && <button onClick={()=>send('host')}>担任主持人</button>}
        <p className="muted">想邀请 AI 主持或参与？打开「对话」，@ 它并说明角色。</p>
      </>}
    </section>
    <section><h2>本局席位</h2><p>主持人　{name(s.host)}</p>
      {s.players.map((id,i)=><p key={id}>{i+1}　{name(id)}</p>)}
      {!s.players.length && <p className="muted">等待玩家加入</p>}
      {can('join') && <button className="primary" onClick={()=>send('join')}>加入推理</button>}
      {can('leave') && <button onClick={()=>send('leave')}>退出席位</button>}
    </section>
  </div>
}

function Decision({s,can,send}) {
  const [note,setNote] = useState('')
  if (!can('answer') && !can('judge')) return null
  const question = can('answer')
  return <div className="decision">
    <strong>{question?'请回答第 '+s.questions.length+' 问':'请判定这份推理'}</strong>
    <p>{(question?s.questions:s.attempts).at(-1).text}</p>
    <input aria-label="裁定说明" value={note} onChange={e=>setNote(e.target.value)}
      placeholder={question?'请求改问时填写原因':'继续推理时填写私下反馈'} />
    <div className="bar">{question ? ['是','否','无关','改问'].map(answer=>
      <button key={answer} disabled={answer==='改问'&&!note.trim()}
        onClick={()=>send('answer',answer==='改问'?{answer,reason:note}:{answer})}>{answer}</button>) :
      <><button className="primary" onClick={()=>send('judge',{verdict:'成立'})}>成立并揭晓</button>
      <button disabled={!note.trim()} onClick={()=>send('judge',{verdict:'继续推理',feedback:note})}>继续推理</button></>}
    </div>
  </div>
}

function Game({s,can,send,name,me}) {
  const [tab,setTab] = useState('questions')
  const [filter,setFilter] = useState('')
  const [source,setSource] = useState(null)
  const [guess,setGuess] = useState('')
  const [draft,setDraft] = useState({ask:'',solve:''})
  const [mode,setMode] = useState('ask')
  const [link,setLink] = useState('')
  const [reveal,setReveal] = useState(false)
  const list = useRef(null)
  const done = s.phase==='finished'
  const host = me===s.host
  const mine = can('ask')
  const qs = s.questions.map((q,i)=>({...q,n:i+1}))
  const visible = source ? qs.filter(q=>q.n===source) : qs.filter(q=>!filter || q.answer===filter)
  const status = done ? '本局已结束' : s.paused ? '已暂停，等待'+(s.absent?'主持人':'玩家')+'返回' :
    mine ? '轮到你了' : '等待 '+name(s.responsible)+' '+({ask:'行动',answer:'回答第 '+qs.length+' 问',judge:'判定推理'}[s.phase])
  useEffect(()=>{
    if(list.current && !source) list.current.scrollTop=list.current.scrollHeight
  },[qs.length,source,filter])
  function locate(i) { setTab('questions'); setSource(i) }
  async function submit() {
    if (await send(mode,{text:draft[mode]})) {
      setDraft({...draft,[mode]:''}); setMode('ask'); setSource(null); setFilter('')
    }
  }
  return <>
    {done ? <section className="result"><h2>{s.winner?name(s.winner)+' 解开了谜题':'本局未解开'}</h2>
      {s.solution && <p>采纳的推理　{s.solution}</p>}<p>汤底　{s.secret.truth}</p>
      {can('reset') && <button className="primary" onClick={()=>send('reset')}>再开一局</button>}
    </section> : host && <section className="result">
      <details><summary>查看汤底 · 仅主持人可见</summary><p>{s.secret?.truth}</p></details>
      <Decision key={s.turnId} {...{s,can,send}} />
      {reveal ? <div className="bar">确定结束本局并公开汤底？
        <button onClick={()=>send('reveal')}>确认揭晓</button><button onClick={()=>setReveal(false)}>取消</button></div> :
        <button onClick={()=>setReveal(true)}>主动揭晓</button>}
    </section>}
    <div className="tabs bar">
      <button aria-pressed={tab==='questions'} onClick={()=>setTab('questions')}>问答</button>
      <button aria-pressed={tab==='clues'} onClick={()=>setTab('clues')}>线索</button>
    </div>
    <div className={'columns '+tab}>
      <section className="records">
        <div className="bar"><h2>问答记录</h2><small>共 {qs.length} 问</small><i/>
          {source ? <button onClick={()=>setSource(null)}>返回列表</button> :
          <select aria-label="筛选回答" value={filter} onChange={e=>setFilter(e.target.value)}>
            <option value="">全部回答</option>{['是','否','无关','改问'].map(x=><option key={x}>{x}</option>)}</select>}
        </div>
        <div className="history" ref={list}>
          {!visible.length && <p className="muted">{qs.length?'没有匹配的问答':'还没有人提问。先找出故事里最反常的地方吧。'}</p>}
          {visible.map(q=><div className="line" key={q.n}>
            <small>{String(q.n).padStart(2,'0')}</small>
            <b className="avatar">{name(q.author).slice(0,1)}</b><small>{name(q.author)}</small>
            <span>{q.previous && <small>改问 #{q.previous}　</small>}{q.text}{q.reason && <small>　{q.reason}</small>}</span>
            <mark data-answer={q.answer}>{q.answer || (done?'未回答':'待答')}</mark>
            {can('pin') && ['是','否'].includes(q.answer) && (!s.pins.includes(q.n)||link) &&
              <button onClick={async()=>{if(await send('pin',{question:q.n,...(link?{guess:Number(link)}:{})}))setLink('')}}>{link?'关联 #'+link:'上板'}</button>}
          </div>)}
        </div>
        {!host && s.attempts.map((a,i)=><details key={i}><summary>我的推理 · {a.feedback || (done?'已结束':'待判定')}</summary><p>{a.text}</p></details>)}
        {!done && <div className="composer">
          {mine && <div className="bar">
            <textarea rows={mode==='ask'?1:3} aria-label={mode==='ask'?'问题':'完整推理'} value={draft[mode]}
              placeholder={mode==='ask'?'提出能用是或否回答的问题':'还原故事的完整因果…'}
              onChange={e=>setDraft({...draft,[mode]:e.target.value})}/>
            <button className="primary" disabled={!draft[mode].trim()} onClick={submit}>{mode==='ask'?'提问 ↑':'确认提交'}</button>
          </div>}
          <div className="bar"><small role="status">{status}</small><i/>{mine && <>
            <button className="mode" onClick={()=>setMode(mode==='ask'?'solve':'ask')}>{mode==='ask'?'提交我的推理':'返回提问'}</button>
            <button onClick={()=>send('pass')}>跳过本轮</button></>}</div>
        </div>}
      </section>
      <section className="clueboard"><h2>共享线索板</h2>
        {['是','否'].map(answer=><div key={answer}>
          <h4 data-answer={answer}>{answer==='是'?'✓　已证实':'×　已排除'}</h4>
          {s.pins.filter(n=>qs[n-1].answer===answer).map(n=>
            <button className="clue" key={n} onClick={()=>locate(n)}>
              <span>{qs[n-1].text}　{answer}{s.guesses.filter(g=>g.source===n).map((g,i)=><small key={i}>　关联猜想：{g.text}</small>)}</span>
              <small>#{n}</small></button>)}
          {!s.pins.some(n=>qs[n-1].answer===answer) && <small>暂无记录</small>}
        </div>)}
        <h4>◇　待验证</h4>
        {s.guesses.map((g,i)=>!g.source && <div key={i} className="clue pending">
          <span>#{i+1}　{g.text}</span><small>{name(g.author)}</small>
          {can('pin') && <button onClick={()=>{setLink(link===String(i+1)?'':String(i+1));setTab('questions')}}>{link===String(i+1)?'取消':'关联问答'}</button>}
        </div>)}
        {can('guess') && <div className="bar"><input aria-label="猜想" placeholder="写下你的猜想" value={guess} onChange={e=>setGuess(e.target.value)} />
          <button disabled={!guess.trim()} onClick={async()=>{if(await send('guess',{text:guess}))setGuess('')}}>添加猜想</button></div>}
        {mine && <button className="solve" onClick={()=>{setMode('solve');setTab('questions')}}>提交我的推理　→</button>}
      </section>
    </div>
  </>
}

export function Table({state:s,members,me,send,busy,error,refresh,unread,chat}) {
  const name = id=>id ? members.find(m=>m.participantId===id)?.displayName ?? '离场成员' : '等待加入'
  const can = action=>s.actions.includes(action)
  const setup = s?.phase==='setup'
  return <div className="soup">
    <div className="bar"><h1>海龟汤</h1><mark data-answer="是">{setup?'候场':s?.phase==='finished'?'已揭晓':s?.paused?'已暂停':'推理中'}</mark>
      <i/>{s?.host && <small>主持人　{name(s.host)}</small>}
      <details className="rules"><summary>玩法说明</summary><p>主持人只公开汤面。玩家轮流提问，主持人回答是、否、无关或请求改问。用猜想整理思路，轮到你时可提交完整推理。主持人采纳后揭晓汤底。</p></details>
      <button onClick={chat}>对话{unread?' · '+unread:''}</button></div>
    {error && <p role="alert">{error} <button onClick={refresh}>刷新</button></p>}
    {s && <fieldset disabled={busy}>
      <article style={{backgroundImage:'url("'+night+'")'}}>
        <small>◆　{setup?'海龟汤　/　情境推理':'汤面'}</small>
        <h3>{setup?'一起还原真相':s.title}</h3>
        <p>{setup?'一个故事，几条线索。轮流提问，找出被藏起来的那部分。':s.story}</p>
      </article>
      {setup?<Setup {...{s,can,send,name}}/>:<Game {...{s,can,send,name,me}}/>}
    </fieldset>}
  </div>
}
