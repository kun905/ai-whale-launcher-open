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
function page(tools){
  hide('launch',tools);hide('tools',!tools)
  pressed($('open-tools'),tools);pressed($('open-launch'),!tools)
}
bind('open-launch',()=>page(false));bind('open-tools',()=>page(true))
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
const historyEnabled=()=>state.historySync!==false
const setHistory=value=>post('history-sync',value?'on':'off')
bind('history-toggle',()=>setHistory(!historyEnabled()))
function openHistory(){
  if(!$('history-dialog').open)$('history-dialog').showModal()
  $('history-close').focus()
}
function readSource(value){
  if(state.busy||!historyEnabled())return
  historyProblem=''
  $('import-summary').dataset.alert='false'
  label('import-summary','正在检查本机对话文件…')
  post('history-source',value)
}
bind('history-folders',()=>{
  $('history-dialog').close()
  $('source-dialog').showModal()
  readSource('check')
})
bind('import-close',()=>{$('source-dialog').close();openHistory()})
bind('import-toggle',()=>readSource(state.historyOriginals===false?'on':'off'))
bind('project-toggle',()=>{
  if(!state.busy&&historyEnabled())post('project-sync',state.syncProjects===false?'on':'off')
})
bind('import-choose',()=>readSource('choose'))
bind('import-check',()=>readSource('check'))
bind('import-reset',()=>readSource('reset'))
bind('import-now',()=>{$('source-dialog').close();post('history-now')})
bind('history-quick',openHistory)
bind('history-details',openHistory)
bind('history-close',()=>$('history-dialog').close())
bind('history-now',()=>{
  $('history-dialog').close()
  if(!historyEnabled()){setHistory(true);return}
  post('history-now')
})
bind('history-stop',()=>post('cancel'))
$('history-running').addEventListener('cancel',e=>{e.preventDefault();post('cancel')})
let recent=[],recentPage=0,historyProblem=''
bind('history-list',()=>{
  $('history-dialog').close()
  post('history-list')
})
const historyScope=s=>s.mode==='relay'?'AI Whale':s.profiles.find(p=>p.id===s.selected)?.title||'默认账号'
const canReadHistory=s=>s.mode==='relay'?!!s.account&&s.connected:!!s.verified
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
  if(!hits.length)child(list,'p','',keyword?'找不到匹配的对话':'暂无可打开的未归档对话。请查看同步详情。')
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
      post('history-open',item.id)
      $('recent-dialog').close()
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
bind('restore',()=>confirmAction('恢复官方提供商？','只移除本工具写入默认配置的 AI Whale 设置。请先退出 Codex。','恢复配置',()=>post('restore')))
bind('undo-relay',()=>confirmAction('撤销中转配置重建？','将恢复重建前的中转配置。旧设置可能让 Codex 再次无法启动。请先完全退出 Codex。','撤销重建',()=>post('undo-relay')))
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
  if(innerHeight<450)return innerWidth>=748?3:2
  if(innerWidth>=748)return innerHeight>=670?5:3
  if(innerHeight>=806)return 4
  return innerHeight>=588?3:2
}
function drawProfiles(){
  const box=$('list')
  box.replaceChildren()
  const items=[{id:'',title:'默认账号',summary:state.defaultSummary},...state.profiles]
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
  label('official-login',state.verified?'重新登录 ↗':'浏览器登录 ↗')
  for(const item of items.slice(accountPage*size,(accountPage+1)*size)){
    const row=child(box,'div','wl-profile-row')
    const b=child(row,'button','wl-profile')
    b.type='button'
    const identity='account:'+item.id
    const selected=current===identity
    const {email,workspace,plan}=item.summary||{}
    const title=officialAccounts.savedAuthLabel({id:item.id,name:item.title,email,workspaceId:workspace})
    b.title=title
    b.setAttribute('aria-label',[title,plan].filter(Boolean).join(' · '))
    pressed(b,selected)
    child(b,'span','wl-avatar',Array.from(item.title)[0])
    const user=child(b,'span','wl-person')
    const line=child(user,'span','wl-person-title')
    child(line,'b','',item.title)
    if(plan)child(line,'span','wl-plan',plan)
    const details=[email,workspace].filter(Boolean).join(' · ')
    const fallback=selected?(state.verified?'已登录 ChatGPT':'启动时确认官方登录'):'独立账号目录'
    child(user,'span','',details||fallback)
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
      remove.onclick=()=>confirmAction('移除「'+item.title+'」？','仅移除本机列表记录。若需退出 ChatGPT，请先在该账号的 Codex 内注销。','移除',()=>post('remove',item.id))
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
  const count=innerHeight<525?2:4,pages=Math.max(1,Math.ceil(list.length/count))
  marketPage=Math.max(0,Math.min(pages-1,marketPage))
  hide('market-nav',pages<=1)
  label('market-page',(marketPage+1)+' / '+pages)
  $('market-prev').disabled=marketPage===0
  $('market-next').disabled=marketPage===pages-1
  label('advice',list.length?'仅处理当前账号的插件目录。可用插件和权限以 Codex 为准。':'未发现可用来源，请检查 Codex 版本。')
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
  const on=historyEnabled(), result=s.history, warning=!!(on&&result?.warnings)
  const canSync=canReadHistory(s)
  const projects=s.syncProjects!==false
  const status=on?(result?.summary||(projects?'同步对话和项目文件夹 · 管理来源':s.historyOriginals===false?'启动前同步官方和中转账号的历史':'含原 Codex 历史 · 管理来源')):'已关闭 · 保留各账号现有记录'
  $('history-toggle').setAttribute('aria-checked',String(on))
  $('history-toggle').disabled=!!s.busy
  $('history-toggle').title=on?'关闭本机对话同步':'开启本机对话同步'
  $('history-quick').dataset.state=warning?'warning':on?'on':'off'
  label('history-summary',s.historyProgress||status)
  label('history-label',warning?'查看同步详情':on?'本机历史同步已开':'本机历史同步已关')
  $('history-quick').title=on?'只在本机合并。继续对话时会使用当前服务商。':'在本机工具中管理对话同步'
  label('official-help',on?'各账号独立登录，共用本机对话':'每个账号的登录信息独立保存')
  const originals=s.historyOriginals!==false
  label('sync-mode',on?'启动前同步到「'+scope+'」。'+(originals?'包括原 Codex 和本机各账号。':'仅含启动器内的账号。'):'已关闭。下次开启后，将在启动前自动同步本机对话。')
  hide('project-row',!on)
  $('project-toggle').disabled=!!s.busy||!on
  $('project-toggle').setAttribute('aria-checked',String(projects))
  const found=s.historyFound
  hide('history-folders',!on)
  $('history-folders').disabled=!!s.busy
  label('history-source-label',!originals?'原 Codex 导入已关':found?'原目录找到 '+found.found+' 条':result?.originals!=null?'原目录找到 '+result.originals+' 条':'原 Codex 历史 · 已开')
  $('import-toggle').setAttribute('aria-checked',String(originals))
  $('import-toggle').disabled=!!s.busy
  hide('import-reset',!s.customSource)
  for(const id of ['import-choose','import-reset','import-check'])$(id).disabled=!!s.busy||!originals
  $('import-now').disabled=!!s.busy || !canSync || !originals
  const countText=found?.found||found?.projects?'已找到 '+(found.found||0)+' 条对话'+(projects&&found.projects!=null?'、'+found.projects+' 个项目':'')+'，来自 '+found.roots+' 个目录。':'没有找到记录。可选择原 .codex 或 sessions 文件夹。'
  label('import-summary',historyProblem||(!originals?'已关闭原目录导入。现有副本会保留。':s.busy?'正在检查本机对话文件…':countText+
    (s.customSource?'\n已包含手选目录。':'')+(found?.skipped?'\n部分目录不可读取，请检查权限。':'')+
    (found?.projectIssues?'\n部分项目记录暂不可读，请完全退出 Codex 后重试。':'')+
    (!canSync?'\n请先登录要同步到的账号。':'')))
  const lines=[]
  if(on&&result){
    if(projects&&result.projects>0)lines.push('已同步 '+result.projects+' 个项目'+(result.grouped?' · 新归类 '+result.grouped+' 条对话':''))
    if(projects&&result.missingProjects)lines.push(result.missingProjects+' 个项目路径不可用，请检查本地文件夹。')
    if(projects&&result.projectIssues)lines.push('部分项目未同步，请退出 Codex 后重试或检查版本。')
    if(projects&&result.projectsRemoved)lines.push('本账号已移除 '+result.projectsRemoved+' 个项目，未重新添加。')
    if(result.scanned===0&&!result.projects)lines.push('没有找到对话，请在下方检查历史来源。')
    else if(result.scanned===0)lines.push('没有找到对话，已保留空项目。')
    else lines.push((result.available!=null?'已有 '+result.available+' 条 · ':'')+'新增 '+result.added+' 条 · 更新 '+result.updated+' 条')
    if(result.verifiedTurns)lines.push('已核对 '+result.verifiedTurns+' 轮消息'+(result.repaired?' · 已修复 '+result.repaired+' 条对话正文':'')+(result.branches?' · 含 '+result.branches+' 条分支':''))
    if(result.detailIssues)lines.push(result.detailIssues+' 条正文未确认。请完全退出 Codex，更新桌面端后点「立即同步」。')
    if(result.missingBase)lines.push(result.missingBase+' 条分支缺少可用的父对话。请在「管理来源」选择原来的 .codex 目录。')
    if(projects&&result.sourceProjects===0&&result.available&&!result.projectIssues)lines.push('未找到项目列表，请在「管理来源」选择原 .codex 目录。')
    if(result.conflicts)lines.push(result.conflicts+' 条存在不同分支，已保留各自版本。')
    if(result.skipped)lines.push(result.skipped+' 项暂不支持或正在使用，已跳过。')
    if(result.pending)lines.push(result.pending+' 项尚未确认，请退出 Codex 后重试。')
    if(result.filtered)lines.push(result.filtered+' 条可能受账号筛选影响，可在「本机对话」查找。')
    if(result.removed)lines.push(result.removed+' 条曾在本机移除，未自动恢复。')
  }else lines.push('对话标题和归档状态会保留。账号、密钥和计费仍各自独立。')
  if(on&&!canSync)lines.push('如需立即同步，请先登录所选账号。')
  label('history-info',lines.join('\n'))
  $('history-info').dataset.alert=String(warning)
  label('history-now',on?'立即同步':'开启同步')
  $('history-now').disabled=!!s.busy || (on&&!canSync)
  $('history-list').disabled=!!s.busy || !on || !canSync
  if($('recent-dialog').open){
    if(!canSync || !on)$('recent-dialog').close()
    else for(const btn of $('recent-list').querySelectorAll('button'))btn.disabled=!!s.busy
  }
  const running=$('history-running')
  if(s.historyProgress){
    if($('history-dialog').open)$('history-dialog').close()
    if($('source-dialog').open)$('source-dialog').close()
    label('history-working',s.historyProgress)
    if(!running.open)running.showModal()
  }else if(running.open)running.close()
}
function drawTools(s){
  const scope=historyScope(s)
  drawHistory(s,scope)
  const lang=s.language||{unavailable:true}
  const status=lang.unavailable?'无法读取设置':lang.changed?'已手动更改':lang.chinese?'简体中文':'使用原语言'
  const summary=status+' · '+scope
  const applying=s.toolProgress?.includes('语言')
  label('language-summary',applying?s.toolProgress:summary)
  $('language-summary').title=summary
  const action=lang.changed?'保留更改':lang.managed?'恢复原语言':lang.chinese?'已是中文':'设为中文'
  label('language-apply',action)
  $('language-apply').disabled=s.busy || lang.unavailable || (lang.chinese&&!lang.managed)
  const detail=(!applying&&s.toolProgress)||('检查官方目录与 Git 来源 · '+scope)
  label('market-summary',detail)
  $('market-summary').title=detail
  $('toolbox').setAttribute('aria-busy',String(!!s.toolProgress))
  for(const button of $('results').querySelectorAll('button'))button.disabled=!!s.busy
}
function draw(){
  const s=state,a=s.account,relay=s.mode==='relay',isPair=!!s.code
  $('app').dataset.theme=s.dark?'dark':'light'
  document.documentElement.style.colorScheme=s.dark?'dark':'light'
  $('theme').setAttribute('aria-label',s.dark?'切换到浅色模式':'切换到深色模式')
  pressed($('direct'),!relay);pressed($('relay'),relay)
  label('version',s.version?'Windows · '+(s.channel==='local'?'本机':s.channel==='portable'?'便携版':'MSIX')+' '+s.version:'Windows · 尚未安装')
  label('install',s.version?'安装与更新':'安装 Codex')
  drawPackages()
  $('restore').title='可移除旧版写入默认目录的 AI Whale 设置'
  hide('restore',s.provider!=='relay')
  hide('undo-relay',!s.canUndoRelay)
  $('undo-relay').disabled=!!s.busy
  label('update-label',(s.portable?'便携版':'安装版')+' · '+s.updateLabel)
  hide('banner',!s.latest)
  hide('update',!!s.latest)
  $('banner').querySelector('span').textContent='更新至 '+s.latest
  if($('main').hidden)return
  for(const id of ['update','check'])$(id).disabled=s.checking
  for(const id of ['direct','relay','primary','install','manage','add','restore','refresh','logout','scan','upgrade','forget','official-login'])$(id).disabled=s.busy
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
  const profile=s.profiles.find(p=>p.id===s.selected)
  let action=profile?'使用「'+profile.title+'」启动 Codex':'使用官方账号启动 Codex'
  let hint='通过官方浏览器授权，登录后可直接启动'
  if(s.verified)hint='官方直连，使用所选 ChatGPT 账号'
  else action='登录并启动 Codex'
  if(s.authTitle)action='等待浏览器授权…'
  if(s.provider==='external')hint='已保留原提供商配置，使用独立目录启动'
  if(relay){
    action=a?'使用 AI Whale 启动 Codex':s.connected?'刷新账户':isPair?'等待登录确认…':'在此窗口登录'
    hint='每台电脑独立授权，可在网站随时撤销'
    if(a){
      label('user',a.name||'AI Whale');label('email',a.email)
      $('user').title=a.name||'AI Whale';$('email').title=a.email
      label('money',money(a.balance));label('spent',money(a.today))
      drawGroups(a)
      const group=allowed(a).find(g=>g.id===a.group_id)
      if(!group)action=allowed(a).length?'请先选择本机分组':'暂无可用 GPT 分组'
      hint=!group?'选择只在这台电脑生效，其他设备保持原分组':!a.enabled?'当前授权或分组不可用，请核对分组和限额':group.subscription?'本机使用订阅分组，套餐用尽后不会自动扣余额':'本机按余额计费，可在网站为本机设置限额'
      if(group&&a.enabled&&historyEnabled())hint='本机历史同步已开，续聊上下文将发往 AI Whale'
      $('primary').disabled=s.busy||!a.enabled||!group
    }
  }
  if(action.length>23)action='使用所选官方账号启动 Codex'
  label('primary',action);label('message',hint)
  $('primary').title=hint
}
bind('primary',()=>{
  const relay=state.mode==='relay'
  if(relay && !state.account){post(state.connected?'refresh':'login');return}
  if(!state.version){installer();return}
  post('launch')
})
bridge.addEventListener('message',e=>{
  const {type,data}=e.data
  if(type==='state'){
    if(state && (state.mode!==data.mode || state.selected!==data.selected || state.channel!==data.channel || state.version!==data.version)){
      drawMarkets(null);editing='';manage=false
      hide('language-guide',true)
      $('language-help').setAttribute('aria-expanded','false')
      if($('dialog').open)$('dialog').close()
      if($('history-dialog').open)$('history-dialog').close()
      if($('recent-dialog').open)$('recent-dialog').close()
      if($('source-dialog').open)$('source-dialog').close()
    }
    if(state && ((!state.version&&data.version) || (state.channel!==data.channel&&data.version))){
      showInstaller=false;page(false)
    }
    if(state?.version&&!data.version){showInstaller=false;channel='msix';page(false)}
    state=data;draw()
  }
  if(type==='progress' && state){
    state.packageProgress=data
    showProgress(data)
  }
  if(type==='tip')tip(data)
  if(type==='repair-choice' && state.mode==='relay')confirmAction('重建中转启动配置？','原配置无法安全合并。确认后先加密备份，再重建 AI Whale 独立目录的 config.toml。该目录的自定义设置会重置，对话和官方账号保持不变。可在本机工具撤销。','备份并重建',()=>post('rebuild-relay'))
  if(type==='installed'){
    showInstaller=false;channel=data==='portable'?'portable':'msix'
    for(const id of ['locate-dialog','registration-dialog'])if($(id).open)$(id).close()
    page(false)
    if(state?.version)draw()
  }
  if(type==='install-error')openRegistration(data)
  if(type==='locate-error')openLocate(data)
  if(type==='history-problem'){
    historyProblem=data
    label('import-summary',data)
    $('import-summary').dataset.alert='true'
  }
  if(type==='history-list' && state?.version && historyEnabled() && canReadHistory(state)){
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
