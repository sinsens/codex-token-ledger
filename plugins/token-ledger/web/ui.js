'use strict'
const $ = id => document.getElementById(id)
const html = value => String(value).replaceAll('&','&amp;').replaceAll('<','&lt;').replaceAll('>','&gt;').replaceAll('"','&quot;')
const exact = n => n.toLocaleString('en-US')
function fmt(n) {
  if (!data.compact || n<1000) return exact(n)
  const units=['','K','M','B','T']
  let index=1, divisor=1000
  while(index<units.length-1 && n>=999.995*divisor) {index++;divisor*=1000}
  return Math.round(n*100/divisor)/100+' '+units[index]
}
const usd = n => n === null ? '—' : '$' + n.toLocaleString('en-US',{minimumFractionDigits:2,maximumFractionDigits:n>0 && n<0.1?6:2})
const keys = ['normal','cached','written','output']
const labels = ['普通输入','缓存读取','缓存写入','输出']
const views = {project:'项目',session:'会话',day:'日期',model:'模型'}
const token = location.hash.slice(1) || sessionStorage.ledger
if (location.hash) {
  sessionStorage.ledger = token
  history.replaceState(null,'','/')
}
const msDay = 86400000
const shift = (s,n) => new Date(Date.parse(s)+n*msDay).toISOString().slice(0,10)
let data, view, page=0, selected='', sort='total', direction=-1, activeSpan=0, busy=false, toastTimer
const perPage=16
function message(text) {
  $('toast').textContent=text
  $('toast').hidden=false
  clearTimeout(toastTimer)
  toastTimer=setTimeout(()=>$('toast').hidden=true,2500)
}
function options(id, caption, list) {
  const el=$(id), old=el.value
  el.innerHTML='<option value="">'+caption+'</option>'+list.map(([key,name,title])=>
    '<option value="'+html(key)+'" title="'+html(title||name)+'">'+html(name)+'</option>').join('')
  el.value=old
  if (el.selectedIndex<0) el.selectedIndex=0
}
async function sync(change={action:'get'}) {
  if (busy) {if(change.action!=='get') message('正在更新，请稍后重试'); return false}
  busy=true
  $('refresh').disabled=true
  try {
    const res=await fetch('/api',{method:'POST',headers:{'X-Ledger':token,'Content-Type':'application/json'},body:JSON.stringify(change)})
    if (res.status===204) return true
    if (!res.ok) throw Error(res.status)
    data=await res.json()
    $('compact').checked=data.compact
    $('compact').disabled=false
    $('error').hidden=true
    $('updated').textContent='已更新 '+data.updated
    const projectEntries=Object.entries(data.projects).map(([id,[name,path]])=>[id,name,path])
    const names=projectEntries.map(e=>e[1])
    for (const entry of projectEntries) {
      if(names.indexOf(entry[1])!==names.lastIndexOf(entry[1])) entry[1]=entry[2]
    }
    options('project','全部项目',projectEntries.sort((a,b)=>a[1].localeCompare(b[1],'zh')))
    options('model','全部模型',[...new Set(data.rows.map(r=>r.model))].sort().map(m=>[m,m]))
    if(!view) {
      setView(data.view)
      $('only').checked=data.only
    }
    if(activeSpan) dates(activeSpan)
    if(selected&&!data.sessions[selected]) selected=''
    render()
    if($('pricing').open) renderPrices()
    return true
  } catch (e) {
    const msg=e.message==='400'?'保存失败，请检查模型名称与价格。':'连接中断，请从开始菜单重新打开「Codex 用量账本」。'
    $('error').textContent=msg
    $('error').hidden=false
    $('updated').textContent='更新失败'
    if($('editor').open) $('autoHint').textContent=msg
    return false
  } finally {
    busy=false
    $('refresh').disabled=false
  }
}
function dates(n) {
  activeSpan=n
  $('start').value=n?shift(data.today,1-n):''
  $('end').value=n?data.today:''
}
function setView(v) {
  view=v
  sort=view==='day'?'key':'total'
  direction=-1
  page=0
}
function group(rows, key) {
  const groups=new Map()
  for (const r of rows) {
    const k=key(r)
    if (!groups.has(k)) groups.set(k,{key:k,total:0,cost:0,missing:0,requests:0,reasoning:0,normal:0,cached:0,written:0,output:0,ids:new Set(),latest:''})
    const obj=groups.get(k)
    for(const field of [...keys,'total','requests','reasoning']) obj[field]+=r[field]
    obj.ids.add(r.sid)
    if(r.day>obj.latest) obj.latest=r.day
    if(r.cost===null) obj.missing+=r.total
    else obj.cost+=r.cost
  }
  return [...groups.values()]
}
function sum(rows) {
  return group(rows,()=>0)[0]||{total:0,cost:0,missing:0,ids:new Set(),requests:0,normal:0,cached:0,written:0,output:0}
}
function money(obj) {
  return obj.missing===obj.total && obj.total?'待定价':usd(obj.cost)+(obj.missing?' *':'')
}
function trend(rows,all,start,end) {
  const first=start||rows[0]?.day||data.today, last=end||rows.at(-1)?.day||data.today
  const days=Math.max(1,1+Math.round((Date.parse(last)-Date.parse(first))/msDay))
  const width=days<=50?1:days<=350?7:Math.ceil(days/48)
  const buckets=Array.from({length:Math.ceil(days/width)},()=>[])
  for (const r of rows) buckets[Math.floor((Date.parse(r.day)-Date.parse(first))/msDay/width)].push(r)
  const values=buckets.map(sum)
  const max=Math.max(1,...values.map(v=>v.total))
  $('trendTitle').textContent='用量趋势 · '+(width===1?'每日':width+' 天一组')
  $('peak').textContent=rows.length?'峰值  '+fmt(max):''
  $('chart').innerHTML=values.map((v,i)=>{
    const from=shift(first,width*i), to=shift(first,Math.min(days-1,width*(i+1)-1))
    const title=from+(to===from?'':' 至 '+to)+'\n'+fmt(v.total)+' Token  ·  '+money(v)
    return '<button class="bar" aria-label="'+html(title)+'" data-from="'+from+'" data-to="'+to+'">'+keys.map(k=>
      '<i style="background:var(--'+k+');height:'+100*v[k]/max+'%"></i>').join('')+'</button>'
  }).join('')
  $('axis').innerHTML='<span>'+html(first)+'</span><span>'+(first===last?'':html(last))+'</span>'
  $('legend').innerHTML=keys.map((k,i)=>'<span><i style="background:var(--'+k+')"></i>'+labels[i]+' <b>'+fmt(all[k])+'</b></span>').join('')
}
function nameCell(row) {
  let name=row.key, detail='', icon='', title=''
  if(view==='project') {
    const [label,path]=data.projects[row.key]
    name=label; detail=row.ids.size+' 个会话 · '+path; title=path
  } else if(view==='session') {
    const s=data.sessions[row.key]
    name=s.name; title=row.key
    detail=(s.archived?'归档 · ':'')+(s.fork?'分支 · ':'')+data.projects[s.project][0]+' · '+row.latest+' · '+row.key.slice(0,12)
    icon='<button class="star '+(s.pin?'on':'')+'" data-pin="'+html(row.key)+'" aria-label="'+(s.pin?'取消星标':'设为星标')+'">'+(s.pin?'★':'☆')+'</button>'
  } else detail=row.ids.size+' 个会话'
  return '<td><div class="name">'+icon+'<div><button class="link" data-key="'+html(row.key)+'" title="'+html(name+' '+title)+'">'+html(name)+'</button><small title="'+html(detail)+'">'+html(detail)+'</small></div></div></td>'
}
function render() {
  if(!data) return
  const start=$('start').value,end=$('end').value,project=$('project').value,model=$('model').value
  const q=$('search').value.trim().toLowerCase()
  const invalid=start && end && start>end
  const rows=data.rows.filter(r=>{
    const s=data.sessions[r.sid]
    return (!start||r.day>=start)&&(!end||r.day<=end)&&(!selected||r.sid===selected)&&
      (!project||project===s.project)&&(!model||model===r.model)&&
      (view!=='session'||!$('only').checked||s.pin)&&
      (!q||[...data.projects[s.project],s.name,r.sid,r.model].join(' ').toLowerCase().includes(q))
  })
  const all=sum(rows),projects=new Set(rows.map(r=>data.sessions[r.sid].project))
  $('total').textContent=fmt(all.total)
  $('total').title=exact(all.total)+' Token'
  $('count').textContent=projects.size+' 个项目  /  '+all.ids.size+' 个会话  /  '+exact(all.requests)+' 次用量记录'
  $('cost').textContent=money(all)
  $('coverage').textContent=all.missing?'未定价 '+fmt(all.missing)+' Token，已排除':'按当前模型单价估算'
  const warnings=[]
  if(invalid) warnings.push('起始日期不能晚于结束日期。')
  if(all.missing) warnings.push('部分模型尚未定价，请在「模型价格」中补充。')
  if(data.stats.errors||data.stats.malformed) warnings.push(data.stats.errors+' 个文件无法读取，'+data.stats.malformed+' 条记录无法解析。')
  if(data.stats.missing) warnings.push(data.stats.missing+' 个会话缺少日志，未计入统计。')
  $('notice').hidden=!warnings.length
  $('notice').textContent=warnings.join(' ')
  trend(rows,all,invalid?'':start,invalid?'':end)
  for(const b of document.querySelectorAll('[data-span]')) b.classList.toggle('on',Number(b.dataset.span)===activeSpan)
  for(const b of document.querySelectorAll('[data-view]')) b.classList.toggle('on',b.dataset.view===view)
  $('onlyLabel').hidden=view!=='session'
  $('selected').hidden=!selected
  if(selected) $('selected').innerHTML='<button class="bare">← 全部会话</button>'+html(data.sessions[selected].name)+' · '+html(selected)
  const groups=group(rows,r=>({project:data.sessions[r.sid].project,session:r.sid,model:r.model,day:r.day})[view])
  const value=g=>sort==='key'&&view==='project'?data.projects[g.key][0]:sort==='key'&&view==='session'?data.sessions[g.key].name:g[sort]
  groups.sort((a,b)=>{
    if(view==='session'&&data.sessions[a.key].pin!==data.sessions[b.key].pin) return data.sessions[a.key].pin?-1:1
    return direction*(typeof value(a)==='string'?value(a).localeCompare(value(b),'zh'):value(a)-value(b))
  })
  const cols=['key','total',...keys,'cost']
  const titles=[views[view],'总 Token',...labels,'预估费用']
  $('head').innerHTML='<tr>'+cols.map((k,i)=>'<th><button data-sort="'+k+'">'+titles[i]+(k===sort?direction<0?' ↓':' ↑':'')+'</button></th>').join('')+'</tr>'
  page=Math.max(0,Math.min(page,Math.ceil(groups.length/perPage)-1))
  const pos=page*perPage
  $('items').innerHTML=groups.slice(pos,pos+perPage).map(r=>'<tr>'+nameCell(r)+'<td class="num" title="'+exact(r.total)+' Token">'+fmt(r.total)+'</td>'+
    keys.map(k=>'<td title="'+exact(r[k])+' Token'+(k==='output'?'，含推理 '+exact(r.reasoning):'')+'">'+fmt(r[k])+'</td>').join('')+
    '<td class="price" title="'+(r.missing?fmt(r.missing)+' Token 未定价':usd(r.cost))+'">'+money(r)+'</td></tr>').join('')||
    '<tr><td colspan="7">没有匹配的用量记录，试试重置筛选。</td></tr>'
  $('previous').disabled=!page
  $('next').disabled=pos+perPage>=groups.length
  $('pageInfo').textContent=(groups.length?pos+1:0)+' – '+Math.min(pos+perPage,groups.length)+' / '+groups.length+' 条'
}
function renderPrices() {
  $('source').textContent='美元 / 百万 Token · '+(data.autoCount?'自动读取 CC Switch 的 '+data.autoCount+' 项价格，手动价格优先。':'自动价目表不可用，请手动填写。')
  const q=$('filterPrice').value.toLowerCase()
  $('rateRows').innerHTML=Object.entries(data.rates).filter(([m])=>m.toLowerCase().includes(q)).map(([m,r])=>
    '<tr><td title="'+html(m)+'">'+html(m)+'</td>'+(r.manual||r.auto||['—','—','—','—']).map(v=>'<td>'+v+'</td>').join('')+
    '<td>'+(r.manual?'手动':r.auto?'自动':'待定价')+'</td><td><button class="link" data-rate="'+html(m)+'">编辑</button></td></tr>').join('')||'<tr><td colspan="7">没有匹配的模型</td></tr>'
}
function edit(model) {
  const r=data.rates[model],rate=r?.manual||r?.auto
  $('modelName').value=model
  $('modelName').readOnly=!!model
  $('fields').innerHTML=keys.map((k,i)=>'<label>'+labels[i]+'<input type="number" id="rate'+i+'" min="0" max="100000000" step="any" required value="'+(rate?.[i]??'')+'"></label>').join('')
  $('autoHint').textContent=r?.auto?'自动价格  '+r.auto.join(' / '):'未匹配自动价格'
  $('revert').style.visibility=r?.manual?'visible':'hidden'
  $('revert').textContent=r?.auto?'恢复自动':'清除手动价格'
  $('editor').showModal()
}
async function saveRate(value) {
  const model=$('modelName').value.trim()
  if(!model) return $('modelName').focus()
  if (await sync({action:'rate',model,value})) $('editor').close()
}
$('editForm').onsubmit=e=>{e.preventDefault();saveRate(keys.map((_,i)=>$('rate'+i).valueAsNumber))}
$('revert').onclick=()=>saveRate(null)
$('filterPrice').oninput=renderPrices
$('rateRows').onclick=e=>{if(e.target.dataset.rate) edit(e.target.dataset.rate)}
$('newRate').onclick=()=>edit('')
$('prices').onclick=()=>{if(data){$('filterPrice').value='';renderPrices();$('pricing').showModal()}}
for(const b of document.querySelectorAll('.close')) b.onclick=()=>b.closest('dialog').close()
let checkingHover=false, hoverState=null, checkOnly=true
async function updateHover(change={action:'hover-status'}) {
  if(checkingHover)return
  checkingHover=true
  const input=$('hover'), fallback=$('restartHover'), restart=$('reloadHover')
  input.disabled=fallback.disabled=restart.disabled=true
  $('hoverState').textContent=change.action==='hover-status'?'正在检查…':'正在设置…'
  try {
    const res=await fetch('/api',{method:'POST',headers:{'X-Ledger':token,'Content-Type':'application/json'},body:JSON.stringify(change)})
    if(res.status===404){$('hoverTools').hidden=true;return}
    if(!res.ok)throw Error()
    hoverState=await res.json()
    const {enabled,running,blocked,paused}=hoverState
    checkOnly=false
    input.checked=enabled
    restart.hidden=!enabled || !running || paused
    $('hoverState').textContent=!enabled?'已关闭':paused?'插件已禁用':!running?'未运行':blocked?'仅本次运行':'登录自启'
    $('hoverIssue').hidden=!(paused && enabled) && !blocked && enabled===running
    $('hoverMessage').textContent=paused && enabled?'请在 Codex 的插件设置中启用「Codex 用量账本」，切回 Codex 后悬浮提示会自动恢复。':
      blocked?'Windows 已禁用登录启动，请在「设置 → 应用 → 启动」中启用「Codex 用量悬浮提示」。':
      enabled?'悬浮提示已开启，但程序未运行。':'悬浮程序仍在运行，登录启动项已缺失。'
    fallback.hidden=(blocked && running) || (paused && enabled)
    fallback.textContent='恢复运行'
    if(change.action!=='hover-status' && $('hoverIssue').hidden)
      message(change.action==='hover-restart'?'已重启侧栏悬浮':enabled?'已开启侧栏悬浮和登录自启':'已关闭侧栏悬浮和登录自启')
  } catch {
    restart.hidden=true
    checkOnly=true
    input.checked=hoverState?.enabled ?? false
    $('hoverState').textContent='状态未知'
    $('hoverMessage').textContent='未能确认悬浮状态，请重试。组件缺失时请重新运行安装脚本。'
    $('hoverIssue').hidden=fallback.hidden=false
    fallback.textContent='重新检查'
  } finally {
    checkingHover=false
    input.disabled=checkOnly
    fallback.disabled=restart.disabled=false
  }
}
$('hover').onchange=e=>updateHover({action:'hover',value:e.target.checked})
$('restartHover').onclick=()=>updateHover(checkOnly?undefined:{action:'hover-restart'})
$('reloadHover').onclick=()=>updateHover({action:'hover-restart'})
$('refresh').onclick=()=>{sync();updateHover()}
$('compact').onchange=async e=>{
  const input=e.target
  input.disabled=true
  if(!await sync({action:'compact',value:input.checked})) input.checked=data.compact
  input.disabled=false
}
$('presets').onclick=e=>{if(data && e.target.dataset.span){dates(+e.target.dataset.span);page=0;render()}}
$('views').onclick=async e=>{
  const target=e.target.dataset.view
  if(!data||!target)return
  if(target==='session') $('only').checked=data.only
  setView(target);render()
  if(data.view!==target) await sync({action:'view',value:target})
}
$('items').onclick=async e=>{
  const {pin,key}=e.target.dataset
  if(pin) {await sync({action:'pin',sid:pin,value:!data.sessions[pin].pin});return}
  if(!key)return
  if(view==='project') $('project').value=key
  if(view==='session') selected=key
  if(view==='day') {$('start').value=$('end').value=key;activeSpan=null}
  if(view==='model') $('model').value=key
  $('only').checked=false
  setView(view==='session'?'day':'session')
  render()
}
$('head').onclick=e=>{
  const key=e.target.dataset.sort
  if(key){direction=sort===key?-direction:-1;sort=key;page=0;render()}
}
$('selected').onclick=()=>{selected='';setView('session');render()}
$('previous').onclick=()=>{page--;render()}
$('next').onclick=()=>{page++;render()}
$('reset').onclick=()=>{
  if(!data)return
  $('search').value=$('project').value=$('model').value=selected=''
  $('only').checked=false;page=0;dates(0);render()
  if(data.only) sync({action:'only',value:false})
}
for(const id of ['start','end','search','project','model','only']) $(id).oninput=()=>{
  if(id==='start'||id==='end')activeSpan=null
  if(id==='project'||id==='search')selected=''
  page=0;render()
  if(id==='only') sync({action:'only',value:$('only').checked})
}
$('chart').onpointermove=e=>{
  const title=e.target.getAttribute('aria-label')
  $('tip').hidden=!title
  if(title){$('tip').textContent=title;$('tip').style.left=Math.min(e.clientX+12,innerWidth-260)+'px';$('tip').style.top=Math.max(e.clientY-80,5)+'px'}
}
$('chart').onpointerleave=()=>$('tip').hidden=true
$('chart').onclick=e=>{
  if(!e.target.dataset.from)return
  $('tip').hidden=true;$('start').value=e.target.dataset.from;$('end').value=e.target.dataset.to
  activeSpan=null;page=0;render()
}
sync()
updateHover()
setInterval(()=>sync({action:document.hidden?'ping':'get'}),60000)
