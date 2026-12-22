(()=>{
'use strict'
const $ = id => document.getElementById('wl-'+id)
const bridge = window.chrome.webview
const post = (action,value='')=>bridge.postMessage({action,value:String(value)})
const hide = (id,hidden)=>{$(id).hidden=!!hidden}
const label = (id,text)=>{$(id).textContent=text}
const pressed = (node,flag)=>node.setAttribute('aria-pressed',String(!!flag))
const bind = (id,fn)=>{$(id).onclick=fn}
const child = (parent,tag,cls='',text='')=>{
  const n=document.createElement(tag)
  if(cls)n.className=cls
  n.textContent=text
  parent.append(n)
  return n
}
let state,manage=false,toastTimer,showInstaller=false,channel='msix',previousFilter=''
let accountPage=0,marketPage=0,markets=null
const money = n=>'$'+Number(n).toFixed(2)
function tip(message){
  label('toast',message);hide('toast',false)
  clearTimeout(toastTimer);toastTimer=setTimeout(()=>hide('toast',true),4400)
}
bind('toast',()=>hide('toast',true))
function confirmAction(title,text,action,fn){
  label('question',title);label('detail',text);label('accept',action)
  bind('accept',()=>{$('dialog').close();fn()})
  $('dialog').showModal()
  $('stay').focus()
}
bind('stay',()=>$('dialog').close())
const showIndicator=createSideIndicator($('nav'))
const pages=['launch','history','tools']
function page(name){
  for(const pane of pages){
    const active=name===pane
    const button=$('open-'+pane)
    hide(pane,!active)
    pressed(button,active)
    button.classList.toggle('active',active)
  }
  $('screen').scrollTop=0
  showIndicator(name)
}
for(const pane of pages)bind('open-'+pane,()=>page(pane))
bind('theme',()=>post('theme'))
bind('direct',()=>post('mode','direct'));bind('relay',()=>post('mode','relay'))
function installer(open=true){
  showInstaller=open
  if(open)channel=state.channel==='portable'?'portable':'msix'
  draw()
}
function showProgress(step){
  const phases={
    prepare:['准备安装 Codex',0],download:['正在下载 Codex',0],
    verify:['正在验证安装包',1],extract:['正在解压便携版',2],
    install:['正在安装 Codex',2],check:['正在检测 Codex',3]
  }
  const [title,index]=phases[step.phase]||phases.check
  label('install-title',title)
  label('install-intro',step.phase==='download'?'来自 OpenAI 的 Windows x64 官方安装包':'完成检测后将自动进入启动器')
  label('progress-text',step.detail)
  const percent=Number.isFinite(step.percent)?Math.min(100,Math.max(0,step.percent)):null
  label('progress-number',percent===null?'':percent+'%')
  if(percent===null)$('meter').removeAttribute('value')
  else $('meter').value=percent
  hide('steps',!state.packageProgress)
  Array.from($('steps').children).forEach((el,i)=>{el.dataset.status=i===index?'current':i<index?'done':'next'})
  hide('stop-download',!step.cancellable)
  label('stop-download',step.phase==='download'?'取消下载':'取消安装')
}
function drawPackages(){
  const first=!state.version,progress=state.packageProgress,working=!!progress||state.probing
  const local=state.localVersion
  hide('use-local',!local||state.channel==='local'&&!first)
  label('local-version',(state.localName||'Codex')+' · '+(local||''))
  label('locate-label',first?'已安装 Codex？':state.channel==='local'?'更换本机程序':'使用已有版本')
  for(const id of ['locate-file','locate-folder','use-local','appinstaller','retry-msix','registration-detect','pending'])$(id).disabled=!!state.busy
  hide('installer-restore',!!state.version||!state.shared?.canRestore)
  $('installer-restore').disabled=!!state.busy
  hide('pending',!state.pendingPackage||channel!=='msix')
  const open=first||showInstaller||!!progress
  hide('main',open);hide('installer',!open)
  $('install').setAttribute('aria-expanded',String(open))
  if(!open)return
  $('installer').dataset.first=String(first)
  hide('close-installer',first||working)
  hide('progress',!working)
  hide('install-options',working)
  if(working){
    showProgress(progress||{phase:'check',detail:'正在确认桌面端和命令行程序可用'})
    return
  }
  label('install-title',!first?'安装与更新':state.probeIssue?'需要检查 Codex':'连接或安装 Codex')
  label('install-intro',state.probeIssue||(!first?'选择要安装、更新或使用的版本':'可以使用已有程序，也可以在下方安装新版本。'))
  const box=$('packages')
  box.replaceChildren()
  for(const [key,title,subtitle,version] of [
    ['msix','MSIX 版','由 Windows 管理',state.msix],
    ['portable','便携版','独立解压，免注册',state.unpacked]
  ]){
    const row=child(box,'button','wl-package')
    row.id='wl-pkg-'+key;row.type='button'
    row.disabled=state.busy;pressed(row,key===channel)
    row.onclick=()=>{channel=key;drawPackages();$('pkg-'+key).focus({preventScroll:true})}
    const titleLine=child(row,'b','',title)
    if(version && state.version && key===state.channel)child(titleLine,'span','','当前')
    else if(first && !version && key==='msix')child(titleLine,'span','','推荐')
    child(row,'small','',version?'v'+version:subtitle)
    child(row,'i')
  }
  const installed=channel==='msix'?state.msix:state.unpacked
  const use=installed&&(channel!==state.channel||first)
  hide('use-package',!use)
  label('use-package',channel==='msix'?'使用 MSIX 版':'使用便携版')
  label('start-install',installed?'检查并更新':'安装 Codex')
  label('source',installed?'检测官方版本，更新前请退出 Codex':'OpenAI 官方来源 · Windows x64 · 约 745 MB')
  for(const id of ['local','store','locate','start-install','use-package','detect','close-installer'])$(id).disabled=state.busy
}
bind('install',()=>installer())
bind('close-installer',()=>installer(false))
bind('start-install',()=>post('install',channel))
bind('use-package',()=>post('channel',channel))
bind('local',()=>post('install','local-'+channel))
function openLocate(problem=''){
  hide('locate-note',!problem)
  label('locate-note',problem)
  if(!$('locate-dialog').open)$('locate-dialog').showModal()
}
bind('locate',()=>openLocate())
bind('locate-close',()=>$('locate-dialog').close())
for(const kind of ['file','folder'])bind('locate-'+kind,()=>{
  $('locate-dialog').close()
  post('locate',kind)
})
bind('use-local',()=>{$('locate-dialog').close();post('channel','local')})
function openRegistration(message){
  label('registration-reason',message||'发现之前保留的安装包。可以直接继续，无需重新下载。')
  if(!$('registration-dialog').open)$('registration-dialog').showModal()
}
bind('pending',()=>openRegistration(state.deploymentIssue))
bind('registration-close',()=>$('registration-dialog').close())
bind('registration-detect',()=>{$('registration-dialog').close();post('detect')})
bind('appinstaller',()=>{$('registration-dialog').close();post('install','system')})
bind('retry-msix',()=>{$('registration-dialog').close();post('install','retry')})
bind('detect',()=>post('detect'))
bind('stop-download',()=>post('cancel'))
bind('store',()=>confirmAction('使用 Microsoft Store？','将使用 Windows 应用安装程序安装或更新 Codex。继续即表示接受商店来源和应用许可协议。','继续',()=>post('install','store')))
bind('language-help',()=>{
  hide('language-guide',!$('language-guide').hidden)
  $('language-help').setAttribute('aria-expanded',String(!$('language-guide').hidden))
})
bind('language-apply',()=>post('language',state.language?.managed?'restore':'chinese'))
bind('source-code',()=>post('source'))
bind('history-quick',()=>page('history'))
function applyChosenChannel(run){
  if(!state.shared?.firstUse){run();return}
  const privacy=state.mode==='relay'?'继续对话时，相关上下文会发给 AI Whale 并按本机分组计费。':'继续对话时，相关上下文会发给官方服务。'
  confirmAction('共用本机 Codex 目录？','将先备份，再切换到「'+historyScope(state)+'」。原项目和对话留在原处。直接打开 Codex 也会使用此通道。'+privacy+'可在「对话与项目」还原设置。','备份并继续',run)
}
bind('history-now',()=>applyChosenChannel(()=>post('history-now')))
bind('history-import',()=>confirmAction('导入旧版对话？','请先退出 Codex。将备份配置并应用「'+historyScope(state)+'」，再从旧版启动器的独立目录导入本机缺少的记录。直接打开 Codex 也会使用切换后的通道。','应用并导入',()=>post('history-import')))
const askRestore=()=>confirmAction('还原原有设置？','请先退出 Codex。将恢复原有的提供商配置，保留本机新增的对话和项目。','还原设置',()=>post('shared-restore'))
bind('shared-restore',askRestore)
bind('installer-restore',askRestore)
bind('history-stop',()=>post('cancel'))
$('history-running').addEventListener('cancel',e=>{e.preventDefault();post('cancel')})
let recent=[],recentPage=0
bind('view-home',()=>{
  label('home-path',state.shared.home)
  $('home-dialog').showModal()
})
bind('home-close',()=>$('home-dialog').close())
$('home-dialog').addEventListener('close',()=>label('home-path',''))
bind('history-list',()=>post('history-list'))
const historyScope=s=>s.mode==='relay'?'AI Whale':s.profiles.find(p=>p.id===s.selected)?.title||'本机 Codex'
const canReadHistory=s=>s.mode==='relay'?!!s.account?.enabled&&s.connected&&allowed(s.account).some(g=>g.id===s.account.group_id):!!s.verified
function drawRecent(){
  if(!$('recent-dialog').open)return
  const keyword=$('recent-search').value.toLowerCase().trim()
  const hits=keyword?recent.filter(t=>t.title.toLowerCase().includes(keyword)):recent
  const count=innerHeight<500?2:innerHeight<580?3:4
  const pages=Math.max(1,Math.ceil(hits.length/count))
  recentPage=Math.min(Math.max(0,recentPage),pages-1)
  $('recent-prev').disabled=recentPage===0
  $('recent-next').disabled=recentPage===pages-1
  label('recent-page',(recentPage+1)+' / '+pages)
  const list=$('recent-list')
  list.replaceChildren()
  if(!hits.length)child(list,'p','',keyword?'找不到匹配的对话':'暂无可打开的未归档对话。')
  for(const item of hits.slice(count*recentPage,count*(recentPage+1))){
    const row=child(list,'button','wl-recent-row')
    row.type='button'
    row.title=item.title
    row.disabled=!!state.busy
    child(row,'b','',item.title)
    child(row,'time','',item.date)
    child(row,'span','','打开 ↗')
    row.onclick=()=>{
      if(state.busy)return
      applyChosenChannel(()=>{
        post('history-open',item.id)
        $('recent-dialog').close()
      })
    }
  }
}
bind('recent-close',()=>$('recent-dialog').close())
bind('recent-prev',()=>{recentPage--;drawRecent()})
bind('recent-next',()=>{recentPage++;drawRecent()})
$('recent-search').oninput=()=>{recentPage=0;drawRecent()}
$('recent-dialog').addEventListener('close',()=>{
  recent=[];recentPage=0
  $('recent-search').value=''
  $('recent-list').replaceChildren()
  label('recent-scope','')
  post('history-dismiss')
})
bind('scan',()=>{if(markets)drawMarkets(null);else post('scan')})
bind('update',()=>post('check'));bind('check',()=>post('check'));bind('releases',()=>post('releases'))
bind('upgrade',()=>confirmAction('下载 '+state.latest+'？','将核验发布签名和文件完整性。下载完成后请退出启动器，'+(state.portable?'解压新版便携包到新目录。':'运行新版安装包完成更新。'),'下载更新',()=>post('download')))
bind('refresh',()=>post('refresh'));bind('devices',()=>post('devices'))
bind('recharge',()=>confirmAction('前往安全收银台？','请确认浏览器当前登录的是 '+(state.account.email||state.account.name)+'。付款后返回这里刷新余额。','打开收银台',()=>post('recharge')))
const logout=()=>confirmAction('撤销本机授权？','当前电脑将无法再发起新的 AI Whale 请求。已开始的请求仍会结算，其他设备不受影响。','撤销并退出',()=>post('logout'))
bind('logout',logout);bind('forget',logout)
bind('cancel-pair',()=>post('cancel'))
bind('browser',()=>post(state.code?'pair-browser':'login-browser'))
bind('internal',()=>post('pair-inside'))
let editing=''
bind('add',()=>{manage=false;editing='';hide('alias',true);if(!state.version){installer();return}post('add')})
bind('official-login',()=>post('official'))
bind('cancel-official',()=>post('cancel'))
bind('cancel-add',()=>{editing='';drawProfiles()})
$('alias').onsubmit=e=>{
  e.preventDefault()
  const name=$('name').value.trim()
  if(name && editing){post('rename',editing+name);$('name').value='';editing='';drawProfiles()}
}
bind('manage',()=>{manage=!manage;editing='';drawProfiles()})
bind('account-prev',()=>{accountPage--;drawProfiles()})
bind('account-next',()=>{accountPage++;drawProfiles()})
function pageSize(){
  if(innerHeight<500)return 2
  return Math.min(8,Math.max(3,Math.floor((innerHeight-338)/65)))
}
function drawProfiles(){
  const box=$('list')
  box.replaceChildren()
  const items=[{id:'',title:'本机 Codex',summary:state.defaultSummary},...state.profiles]
  label('account-count',state.profiles.length?'已保存 '+state.profiles.length:'')
  const current=officialAccounts.nativeAuthSelection({selection:{mode:'account',accountRef:state.selected||''}})
  box.setAttribute('aria-busy',String(!!state.authTitle))
  const size=pageSize()
  const filter=[size,state.selected,items.length].join(':')
  if(filter!==previousFilter){
    accountPage=Math.max(0,Math.floor(items.findIndex(i=>i.id===state.selected)/size))
    previousFilter=filter
  }
  const pages=Math.ceil(items.length/size)
  accountPage=Math.min(pages-1,Math.max(0,accountPage))
  hide('account-nav',pages<=1||!!state.authTitle||!!editing)
  label('account-page',(accountPage+1)+' / '+pages)
  $('account-prev').disabled=accountPage===0
  $('account-next').disabled=accountPage===pages-1
  hide('manage',!state.profiles.length)
  label('manage',manage?'完成':'管理')
  pressed($('manage'),manage)
  hide('official-wait',!state.authTitle)
  hide('alias',!editing)
  hide('list',!!state.authTitle||!!editing)
  hide('official-actions',!!state.authTitle || !state.version || !!editing)
  label('official-title','正在登录「'+state.authTitle+'」')
  hide('official-login',!!state.verified)
  label('official-login','浏览器登录 ↗')
  for(const item of items.slice(accountPage*size,(accountPage+1)*size)){
    const row=child(box,'div','wl-profile-row cx-row cx-row-clickable')
    const b=child(row,'button','wl-profile cx-row-main')
    b.type='button'
    const identity='account:'+item.id
    const selected=current===identity
    const {email,workspace,plan}=item.summary||{}
    const title=officialAccounts.savedAuthLabel({id:item.id,name:item.title,email,workspaceId:workspace})+(item.id?'':' · 跟随 Codex 当前登录')
    b.title=title
    b.setAttribute('aria-label',[title,plan].filter(Boolean).join(' · '))
    pressed(b,selected)
    if(selected)row.dataset.selected='true'
    child(b,'span','wl-avatar cx-row-icon',Array.from(item.title)[0])
    const user=child(b,'span','cx-row-copy')
    const line=child(user,'span','cx-row-title')
    child(line,'strong','',item.title)
    if(plan)child(line,'span','wl-plan cx-badge',plan)
    const details=[email,workspace].filter(Boolean).join(' · ')
    const fallback=selected?(state.verified?'已登录 ChatGPT':'启动时确认官方登录'):'切换时确认登录'
    child(user,'span','cx-row-detail',item.id?details||fallback:'跟随当前登录'+(details?' · '+details:''))
    const status=child(b,'span','wl-status',selected?'已选中':'选择')
    status.dataset.tone=selected?'ok':''
    b.disabled=state.busy
    b.onclick=()=>{
      const chosen=officialAccounts.loginIdentityArgs(identity)
      if(chosen.kind==='account')post('select',chosen.accountRef)
    }
    if(manage && item.id){
      const rename=child(row,'button','wl-text','备注')
      rename.disabled=state.busy
      rename.onclick=()=>{editing=item.id;drawProfiles();$('name').value=item.title;$('name').focus();$('name').select()}
      const remove=child(row,'button','wl-text','移除')
      remove.disabled=state.busy
      remove.onclick=()=>confirmAction('移除「'+item.title+'」？','仅在启动器中隐藏此账号，之后可以重新添加。Codex 会保留登录状态。','移除',()=>post('remove',item.id))
    }
  }
}
const ns='http://www.w3.org/2000/svg'
for(let j=0;j<23;j++){
  const wave=document.createElementNS(ns,'path')
  wave.setAttribute('d','M0 '+(108+j*1.3)+' C99 '+(96-j*2.2)+' 139 '+(150-j*2.1)+' 215 '+(83-j*2.7)+' S313 '+(18+j*4)+' 345 '+(14+4.2*j))
  wave.setAttribute('stroke','currentColor')
  wave.setAttribute('fill','none')
  wave.setAttribute('stroke-width','.8')
  $('waves').append(wave)
}
function allowed(a){
  return [3,6,25].map(id=>(a.groups||[]).find(g=>g.id===id)).filter(Boolean)
}
function drawGroups(a){
  const box=$('tiers')
  box.replaceChildren()
  const groups=allowed(a)
  if(!groups.length){child(box,'small','','当前没有可用分组');return}
  for(const g of groups){
    const selected=a.group_id===g.id
    const level=({3:'low',6:'mid',25:'high'})[g.id]
    const b=child(box,'button','wl-tier wl-'+level)
    b.disabled=state.busy
    pressed(b,selected)
    const plate=child(b,'b','wl-plate')
    const svg=document.createElementNS(ns,'svg'),path=document.createElementNS(ns,'path')
    svg.setAttribute('class','wl-glyph');svg.setAttribute('viewBox','0 0 24 24')
    path.setAttribute('d',({low:'M6 18C1 11 6 6 12 6q5 0 8-4c2 13-4 20-14 16Zm-3 4 5-6 6-5',mid:'m12 2 9 5v10l-9 5-9-5V7Zm0 20V12L3 7m9 5 9-5',high:'M6 4h12l4 6-10 11L2 10Zm-4 6h20M10 4l-2 6 4 11 4-11-2-6'})[level])
    svg.append(path);plate.append(svg,({low:'低价',mid:'标准',high:'高阶'})[level])
    child(b,'i')
    const info=child(b,'span')
    child(info,'strong','',Number(g.rate.toFixed(5))+'×')
    child(info,'small','',g.subscription?'订阅':'余额')
    child(b,'div','group-name',g.name)
    b.onclick=()=>{
      if(selected)return
      confirmAction((a.group_id?'切换到':'选择')+'「'+g.name+'」？','仅这台电脑使用此分组。'+(g.subscription?'使用订阅额度。':'从账户余额扣费。')+'当前文本倍率 '+g.rate+'×，已开始的请求不变。',a.group_id?'确认切换':'确认选择',()=>post('group',g.id))
    }
  }
}
bind('market-prev',()=>{marketPage--;drawMarkets(markets)})
bind('market-next',()=>{marketPage++;drawMarkets(markets)})
function drawMarkets(list){
  if(markets!==list)marketPage=0
  markets=list
  const box=$('results');box.replaceChildren()
  for(const id of ['results','advice','market-nav'])hide(id,!list)
  label('scan',list?'收起':'开始检测')
  $('toolbox').dataset.results=String(!!list)
  if(!list)return
  const count=innerHeight<620?2:4,pages=Math.max(1,Math.ceil(list.length/count))
  marketPage=Math.max(0,Math.min(pages-1,marketPage))
  hide('market-nav',pages<=1)
  label('market-page',(marketPage+1)+' / '+pages)
  $('market-prev').disabled=marketPage===0
  $('market-next').disabled=marketPage===pages-1
  label('advice',list.length?'仅处理本机 Codex 插件目录。可用插件和权限以 Codex 为准。':'未发现可用来源，请检查 Codex 版本。')
  for(const entry of list.slice(marketPage*count,(marketPage+1)*count)){
    const row=child(box,'div','wl-check')
    child(row,'span','',entry.name).title=entry.name
    child(row,'b','',entry.status).dataset.ok=String(!!entry.ok)
    if(!entry.repair)continue
    const verb=entry.curated?(entry.ok?'重建':entry.status==='未初始化'?'初始化':'修复'):'刷新'
    const button=child(row,'button','wl-small',verb)
    button.disabled=!!state.busy
    button.onclick=()=>{
      if(entry.curated){
        confirmAction(verb+'官方插件目录？','将从 GitHub 下载约 34 MB 的 OpenAI 插件目录并校验，原目录会另存为备份。此操作不会安装插件。请先保存任务并退出 Codex。','确认'+verb,()=>post('repair-catalog'))
      }else{
        confirmAction('刷新「'+entry.name+'」？','将调用 Codex 的市场更新命令，从该来源下载最新清单。只继续操作你信任的来源。','确认刷新',()=>post('repair',entry.name))
      }
    }
  }
}
function drawHistory(s,scope){
  const shared=s.shared||{}
  const report=shared.report, result=s.history
  const current=({direct:'官方',relay:'AI Whale',external:'其他配置'})[shared.mode]||'未确认'
  hide('view-home',!shared.home)
  const warning=!!(shared.pending||result?.warnings||report?.missing||report?.locked||report?.encrypted)
  const ready=canReadHistory(s)
  label('history-label',shared.pending?'需要还原设置':warning?'查看本机记录':shared.firstUse?'本机记录说明':'共用本机记录')
  $('history-quick').dataset.state=warning?'warning':shared.firstUse?'new':'on'
  label('history-badge',shared.pending?'上次切换中断':'当前通道 · '+current)
  $('history-badge').dataset.tone=warning?'warn':shared.mode==='external'?'neutral':'ok'
  label('official-help','本机登录由 Codex 管理。旧版账号需在浏览器重新授权一次。')
  const status=shared.pending?'操作中断，请先还原设置':ready?'已选「'+scope+'」 · 请先退出 Codex':s.mode==='relay'?'请先登录 AI Whale 并选择分组':'请先登录官方账号'
  label('history-now-summary',status)
  $('history-now-summary').title=status
  label('shared-restore-summary',shared.canRestore?'恢复原通道，保留新增的对话':'暂无可还原的通道设置')
  $('shared-restore').disabled=!!s.busy||!shared.canRestore
  for(const name of ['history-now','history-list','history-import'])$(name).disabled=!!s.busy||!ready||!!shared.pending
  const details=[]
  if(report){
    details.push('已扫描 '+report.scanned+' 条 · 已调整 '+report.changed+' 条 · 更新索引 '+report.rows+' 行')
    if(report.encrypted)details.push('部分加密上下文可能需要切回原通道和账号续聊')
    if(report.locked)details.push(report.locked+' 条记录被占用')
    if(report.missing)details.push(report.missing+' 条记录缺少文件')
    if(report.compressed)details.push(report.compressed+' 条压缩记录保留原件')
    if(report.preserved)details.push(report.preserved+' 条沿用原生索引')
  }
  label('history-report',details.join(' · '))
  hide('history-report',!details.length)
  const lines=[]
  if(result){
    if(result.added!=null)lines.push('新增 '+result.added+' 条')
    if(result.preserved)lines.push('已保留本机同编号对话 '+result.preserved+' 条')
    if(result.verifiedTurns)lines.push('已核对 '+result.verifiedTurns+' 轮')
    if(result.detailIssues)lines.push(result.detailIssues+' 条正文未确认')
    if(result.missingBase)lines.push(result.missingBase+' 条分支缺少父对话')
    if(result.conflicts)lines.push(result.conflicts+' 条存在分歧，已保留原记录')
    if(result.skipped)lines.push(result.skipped+' 项已跳过')
    if(result.pending)lines.push(result.pending+' 项待确认')
    if(result.filtered)lines.push(result.filtered+' 条可能受账号筛选影响')
    if(!lines.length&&result.summary)lines.push(result.summary)
  }
  label('history-info',lines.join(' · '))
  hide('history-info',!lines.length)
  $('history-info').dataset.alert=String(!!result?.warnings)
  if($('recent-dialog').open){
    if(!ready)$('recent-dialog').close()
    else for(const btn of $('recent-list').querySelectorAll('button'))btn.disabled=!!s.busy
  }
  const running=$('history-running')
  if(s.historyProgress){
    label('history-working',s.historyProgress)
    if(!running.open)running.showModal()
  }else if(running.open)running.close()
}
function drawTools(s){
  const scope=historyScope(s)
  drawHistory(s,scope)
  const lang=s.language||{unavailable:true}
  const status=lang.unavailable?'无法读取设置':lang.changed?'已手动更改':lang.chinese?'简体中文':'使用原语言'
  const summary=status+' · 重启 Codex 后生效'
  const applying=s.toolProgress?.includes('语言')
  label('language-summary',applying?s.toolProgress:summary)
  $('language-summary').title=summary
  const action=lang.changed?'保留更改':lang.managed?'恢复原语言':lang.chinese?'已是中文':'设为中文'
  label('language-apply',action)
  $('language-apply').disabled=s.busy || lang.unavailable || (lang.chinese&&!lang.managed)
  const detail=(!applying&&s.toolProgress)||'检查官方目录与 Git 来源'
  label('market-summary',detail)
  $('market-summary').title=detail
  $('toolbox').setAttribute('aria-busy',String(!!s.toolProgress))
  for(const button of $('results').querySelectorAll('button'))button.disabled=!!s.busy
}
function draw(){
  const s=state,a=s.account,relay=s.mode==='relay',isPair=!!s.code
  document.documentElement.className=$('app').dataset.theme=s.dark?'dark':'light'
  document.documentElement.style.colorScheme=s.dark?'dark':'light'
  $('theme').setAttribute('aria-label',s.dark?'切换到浅色模式':'切换到深色模式')
  for(const id of ['direct','relay']){
    pressed($(id),id===s.mode)
    $(id).dataset.active=String(id===s.mode)
  }
  label('version',s.version?'Windows · '+(s.channel==='local'?'本机':s.channel==='portable'?'便携版':'MSIX')+' '+s.version:'Windows · 尚未安装')
  $('install').title='安装与更新 · '+$('version').textContent
  drawPackages()
  label('update-label',(s.portable?'便携版':'安装版')+' · '+s.updateLabel)
  hide('banner',!s.latest)
  hide('update',!!s.latest)
  $('banner').querySelector('span').textContent='更新至 '+s.latest
  if($('main').hidden)return
  showIndicator(pages.find(name=>!$(name).hidden))
  for(const id of ['update','check'])$(id).disabled=s.checking
  for(const id of ['direct','relay','primary','install','manage','add','refresh','logout','scan','upgrade','forget','official-login'])$(id).disabled=s.busy
  $('scan').disabled=s.busy||!s.version
  drawTools(s)
  hide('accounts',relay);hide('wallet',!relay||!a);hide('pricing',!relay||!a);hide('guide',!relay||!!a)
  hide('cancel-pair',!isPair);hide('code',!isPair);hide('forget',!s.connected)
  label('code',s.code)
  label('guide-title',isPair?'核对本机配对码':s.connected?'正在连接 AI Whale':'登录 AI Whale')
  label('guide-info',isPair?'请核对同一次登录的配对码并确认。5 分钟内有效。':s.connected?'本机已授权，暂时无法加载账户。请重新检查连接。':'直接在此窗口输入中转站邮箱和密码，登录后核对配对码。')
  hide('browser',s.connected)
  hide('internal',!isPair)
  label('browser',isPair?'重新打开授权页 ↗':'使用系统浏览器 ↗')
  $('browser').disabled=s.busy&&!isPair
  drawProfiles()
  let action=s.authTitle?'等待浏览器授权…':s.verified?'启动 Codex':'登录并启动 Codex'
  let hint=s.verified?'启动后，直接打开 Codex 也使用官方通道':'在浏览器完成 ChatGPT 授权'
  if(relay){
    action=a?'启动 Codex':s.connected?'刷新账户':isPair?'等待登录确认…':'在此窗口登录'
    hint='每台电脑独立授权，可在网站随时撤销'
    if(a){
      label('user',a.name||'AI Whale');label('email',a.email)
      $('user').title=a.name||'AI Whale';$('email').title=a.email
      label('money',money(a.balance));label('spent',money(a.today))
      drawGroups(a)
      const group=allowed(a).find(g=>g.id===a.group_id)
      if(!group)action=allowed(a).length?'请先选择本机分组':'暂无可用 GPT 分组'
      hint=!group?'选择只在这台电脑生效，其他设备保持原分组':!a.enabled?'当前授权或分组不可用，请核对分组和限额':'启动后，直接打开 Codex 也通过 AI Whale 续聊和计费'
      $('primary').disabled=s.busy||!a.enabled||!group
    }
  }
  if(s.shared?.pending){
    action='前往还原设置'
    hint='上次切换中断，请先还原设置'
    $('primary').disabled=!!s.busy
  }
  label('launch-label',action);label('message',hint)
  $('primary').title=hint
}
bind('primary',()=>{
  if(state.shared?.pending){page('history');return}
  const relay=state.mode==='relay'
  if(relay && !state.account){post(state.connected?'refresh':'login');return}
  if(!state.version){installer();return}
  applyChosenChannel(()=>post('launch'))
})
bridge.addEventListener('message',e=>{
  const {type,data}=e.data
  if(type==='state'){
    if(state && (state.mode!==data.mode || state.selected!==data.selected || state.channel!==data.channel || state.version!==data.version)){
      drawMarkets(null);editing='';manage=false
      hide('language-guide',true)
      $('language-help').setAttribute('aria-expanded','false')
      if($('dialog').open)$('dialog').close()
      if($('recent-dialog').open)$('recent-dialog').close()
    }
    if(state && ((!state.version&&data.version) || (state.channel!==data.channel&&data.version))){
      showInstaller=false;page('launch')
    }
    if(state?.version&&!data.version){showInstaller=false;channel='msix';page('launch')}
    state=data;draw()
  }
  if(type==='progress' && state){
    state.packageProgress=data
    showProgress(data)
  }
  if(type==='tip')tip(data)

  if(type==='installed'){
    showInstaller=false;channel=data==='portable'?'portable':'msix'
    for(const id of ['locate-dialog','registration-dialog'])if($(id).open)$(id).close()
    page('launch')
    if(state?.version)draw()
  }
  if(type==='install-error')openRegistration(data)
  if(type==='locate-error')openLocate(data)
  if(type==='history-list' && state?.version && canReadHistory(state)){
    recent=data;recentPage=0
    if($('history-running').open)$('history-running').close()
    label('recent-scope','选择后用「'+historyScope(state)+'」打开。继续发消息时会使用该服务商。'+(data.length>=2000?'仅列出最近 2,000 条。':''))
    if(!$('recent-dialog').open)$('recent-dialog').showModal()
    drawRecent()
    $('recent-search').focus()
  }
  if(type==='markets')drawMarkets(data)
})
window.addEventListener('resize',()=>{
  if(!state||!state.version||$('main').hidden)return
  drawProfiles()
  if(markets)drawMarkets(markets)
  drawRecent()
})
post('ready')
})()
