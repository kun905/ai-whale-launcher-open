(()=>{
'use strict'
const $ = id => document.getElementById('wl-'+id)
const whaleLogo=connectWhaleLogo()
const bridge = window.chrome.webview
const scopedActions=new Set(['group','logout','recharge','copy-device','launch','history-list','history-open','history-now','history-import',
  'image-enable','image-confirm','image-disable','image-model','video-enable','video-disable','video-refresh','video-open','video-copy'])
const post = (action,value='')=>{
  const message={action,value:String(value)}
  if(scopedActions.has(action)&&state?.mode==='relay'&&state.usage?.scope)message.scope=state.usage.scope
  bridge.postMessage(message)
  if(action==='launch')whaleLogo.launch()
}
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
let accountPage=0,showDownloads=false,updatedCodex=''
let markets=null,marketOffset=0,marketPending=false
const money = n=>!Number.isFinite(n)?'—':n>0&&n<.01?'<$0.01':'$'+n.toFixed(2)
function tip(message){
  const id=sheet.open?'sheet-note':'toast'
  clearTimeout(toastTimer)
  hide('toast',true);hide('sheet-note',true)
  label(id,message);hide(id,false)
  toastTimer=setTimeout(()=>hide(id,true),4400)
}
bind('toast',()=>hide('toast',true))
function confirmAction(title,text,action,fn,needsFreshUsage=false){
  label('question',title);label('detail',text);label('accept',action)
  $('dialog').dataset.requiresUsage=String(needsFreshUsage&&state.mode==='relay')
  bind('accept',()=>{dismissConfirmation(true);fn()})
  $('dialog').showModal()
  $('stay').focus()
}
function dismissConfirmation(accepted=false){
  const restart=$('dialog').dataset.restart
  label('stay','取消')
  if(restart){
    delete $('dialog').dataset.restart
    if(accepted!==true)post('restart-later',restart)
  }
  if($('dialog').open)$('dialog').close()
  delete $('dialog').dataset.market
  delete $('dialog').dataset.image
  delete $('dialog').dataset.offline
  delete $('dialog').dataset.codex
  imageConsent=null;videoConsent=null;languageConsent=null
  bind('accept',null)
  label('question','');label('detail','')
}
bind('stay',dismissConfirmation)
$('dialog').addEventListener('cancel',dismissConfirmation)
const sheet=$('sheet')
const panes=[...sheet.querySelectorAll('[data-pane]')]
const titles={groups:'本机分组',image:'AI 生图',video:'AI 视频',wallet:'AI Whale 账号',official:'官方账号',login:'登录 AI Whale',settings:'设置',version:'版本与更新',thread:'本机对话'}
const systemMotion=matchMedia('(prefers-reduced-motion: reduce)')
const pages=['launch','history','tools']
const levelNames={3:'低价',6:'标准',25:'高阶'}
const levelIcons={3:'leaf',6:'cube',25:'diamond'}
const marks={
  "user": "M16 7a4 4 0 1 1-8 0 4 4 0 1 1 8 0M4 21v-1a8 6 0 0 1 16 0v1",
  "leaf": "M6 18C1 11 6 6 12 6q5 0 8-4c2 13-4 20-14 16Zm-3 4 5-6 6-5",
  "cube": "m12 2 9 5v10l-9 5-9-5V7Zm0 20V12L3 7m9 5 9-5",
  "diamond": "M6 4h12l4 6-10 11L2 10Zm-4 6h20M10 4l-2 6 4 11 4-11-2-6",
  "check": "M4 12l5 5L20 6"
}
function glyph(name){
  const svg=document.createElementNS(ns,'svg')
  svg.setAttribute('class','wl-glyph')
  svg.setAttribute('viewBox','0 0 24 24')
  svg.setAttribute('aria-hidden','true')
  const path=document.createElementNS(ns,'path')
  path.setAttribute('d',marks[name]);svg.append(path)
  return svg
}
let previousSheet='',waitingFor='',preparingModel=false
function endSheet(){
  if(!sheet.open)return
  sheet.close()
  if(sheet.dataset.view==='thread')clearThread()
  delete sheet.dataset.view
  previousSheet=''
  preparingModel=false
  imageDraft=null
  hide('sheet-note',true)
  if(manage||editing){manage=false;editing='';drawProfiles()}
}
function showSheet(name,back=''){
  clearTierTip()
  if(!state||$('main').hidden||!Object.hasOwn(titles,name))return
  if(name==='groups'&&!relayAccount(state))name='login'
  if(name==='image'&&!imageOffer(state))return
  if(name==='video'&&!videoOffer(state))return
  previousSheet=back
  sheet.dataset.view=name
  label('sheet-title',titles[name])
  hide('sheet-back',!back)
  hide('sheet-note',true)
  for(const pane of panes)pane.hidden=pane.dataset.pane!==name
  if(name==='image'){
    preparingModel=false
    imageDraft=null
    drawImage(state)
  }
  if(!sheet.open)sheet.showModal()
  $('sheet-body').scrollTop=0
  $('sheet-close').focus({preventScroll:true})
}
function closeSheet(){
  if(waitingFor){
    $(waitingFor==='login'?'cancel-pair':'cancel-official').click()
    return
  }
  endSheet()
}
bind('sheet-close',closeSheet)
bind('sheet-back',()=>{if(previousSheet)showSheet(previousSheet)})
sheet.addEventListener('cancel',e=>{e.preventDefault();closeSheet()})
sheet.addEventListener('click',e=>{
  if(e.target!==sheet||waitingFor)return
  const b=sheet.getBoundingClientRect()
  if(e.clientX<b.left||e.clientX>b.right||e.clientY<b.top||e.clientY>b.bottom)closeSheet()
})
function page(name){
  clearTierTip()
  endSheet()
  closeRecent()
  for(const pane of pages){
    const active=name===pane
    const button=$('open-'+pane)
    hide(pane,!active)
    pressed(button,active)
    button.classList.toggle('active',active)
    if(active)button.setAttribute('aria-current','page')
    else button.removeAttribute('aria-current')
  }
  $('screen').scrollTop=0
}
for(const pane of pages)bind('open-'+pane,()=>{
  const target=$(pane).hidden?pane:'launch'
  page(target)
  if(target==='history'&&state.shared?.mode!=='external'&&!$('history-list').disabled)$('history-list').click()
})
for(const button of document.querySelectorAll('.wl-back'))button.onclick=()=>page('launch')
bind('theme',()=>post('theme'))
bind('settings',()=>showSheet('settings'))
bind('preferences',()=>showSheet('settings'))
bind('pref-dark',()=>post('theme'))
bind('pref-motion',()=>post('motion',state.reduceMotion?'on':'off'))
bind('pref-updates',()=>post('updates',state.manualUpdates?'on':'off'))
bind('pref-codex',()=>post('codex-auto',state.codexUpdate?.enabled===false?'on':'off'))
bind('version-link',()=>showSheet('version','settings'))
bind('version-action',()=>{
  if(state.latest){endSheet();startUpdate()}
  else post('check')
})
bind('install-link',()=>{endSheet();$('install').click()})
function signInHere(){
  if(state.mode!=='relay'||state.busy||!needsLogin(state))return
  endSheet()
  post('login')
}
bind('window-login',signInHere)
bind('login',()=>{
  if(needsLogin(state))signInHere()
  else {endSheet();post('refresh')}
})
bind('direct',()=>{if(state.mode!=='direct')post('mode','direct')})
bind('relay',()=>{if(state.mode!=='relay')post('mode','relay')})
const relayAccount=s=>s.mode==='relay'&&!needsLogin(s)?s.account:null
const accountPane=s=>s.mode==='direct'?'official':relayAccount(s)?'wallet':'login'
bind('account',()=>showSheet(accountPane(state)))
bind('details',()=>showSheet(relayAccount(state)?'groups':accountPane(state)))
bind('quick-add',()=>$('add').click())
bind('quick-image',()=>showSheet('image'))
bind('quick-toggle',()=>$('image-toggle').click())
bind('wallet-group',()=>showSheet('groups','wallet'))
bind('wallet-image',()=>showSheet('image','wallet'))
bind('quick-video',()=>showSheet('video'))
bind('quick-video-toggle',()=>$('video-toggle').click())
bind('wallet-video',()=>showSheet('video','wallet'))
bind('groups-refresh',()=>$('refresh').click())
systemMotion.addEventListener('change',()=>{
  if(!state)return
  whaleLogo.sync(state,systemMotion.matches)
  drawPreferences(state)
})
function drawPreferences(s){
  const quiet=!!s.reduceMotion||systemMotion.matches
  document.documentElement.classList.toggle('wl-still',quiet)
  $('pref-motion').disabled=systemMotion.matches
  $('pref-motion').querySelector('small').textContent=systemMotion.matches?'系统已开启减少动态效果':'打开启动器时播放鲸鱼变身。'
  for(const [id,on] of [['dark',s.dark],['motion',!quiet],['updates',!s.manualUpdates]])
    $('pref-'+id).setAttribute('aria-checked',String(!!on))
  $('pref-codex').setAttribute('aria-checked',String(s.codexUpdate?.enabled!==false))
  $('pref-codex').disabled=!!s.busy
  label('version-state',s.latest?$('update-label').textContent:s.updateLabel)
  label('version-action',s.latest?'更新并重启':s.checking?'正在检查…':'检查更新')
  $('version-action').disabled=!!s.checking||!!s.busy
}
function installer(open=true){
  showInstaller=open
  showDownloads=false
  if(open)channel=state.channel==='portable'?'portable':'msix'
  draw()
}
const programSource=channel=>({msix:'MSIX',portable:'便携版',local:'本机'})[channel]||'Codex'
function codexOffer(s,target){
  const update=s.codexUpdate
  return update?.latest&&!update.failed&&['msix','portable'].includes(target)?update[target]:null
}
function codexStatus(s,target){
  const update=s.codexUpdate
  if(update?.checking)return '正在检查 Codex 官方版本…'
  if(update?.failed)return '暂时无法查询官方版本，请检查网络后重试'
  if(codexOffer(s,target))return '可更新至 '+update.latest
  if(update?.latest)return '无需更新 · 官方版本 '+update.latest
  return '检查版本不会下载安装包'
}
function drawCodex(s){
  const update=s.codexUpdate,id=codexOffer(s,s.channel)
  const managed=s.codexManaged!==false&&s.channel!=='local'
  const show=managed&&s.version&&id&&update.enabled&&!update.deferred&&!s.programChoiceRequired&&!s.launcherUpdate&&updatePanel.hidden
  hide('codex-notice',!show)
  if(show){
    const versions=s.version+' → '+update.latest
    if($('codex-versions').textContent!==versions)label('codex-versions',versions)
    $('codex-notice').title=programSource(s.channel)+' · '+versions
  }
  hide('codex-check',!managed||!s.version)
  label('codex-check',update?.checking?'正在检查…':id?'更新 Codex':'检查 Codex 更新')
  for(const key of ['codex-check','codex-apply','codex-later'])$(key).disabled=!!(s.busy||update?.checking)
  if(managed&&s.version&&(update?.checking||update?.latest||update?.failed)){
    label('version',programSource(s.channel)+' '+s.version+' · '+codexStatus(s,s.channel))
  }
}
function requestCodex(target){
  if(state.busy||state.codexUpdate?.checking)return
  const id=codexOffer(state,target)
  if(id)post('codex-update',id)
  else post('codex-check')
}
bind('codex-check',()=>requestCodex(state.channel))
bind('codex-apply',()=>requestCodex(state.channel))
bind('codex-later',()=>{
  const id=codexOffer(state,state.channel)
  if(id)post('codex-later',id)
})
const programs=s=>Array.isArray(s.installations)?s.installations:[]
const activeProgram=s=>!s.programChoiceRequired&&programs(s).find(item=>item.active&&!item.issue)
function drawPrograms(items,showList){
  hide('install-modes',!items.length)
  label('show-programs','本机程序 · '+items.length)
  pressed($('show-programs'),showList)
  pressed($('show-downloads'),!showList)
  hide('program-list',!showList)
  hide('install-downloads',showList)
  hide('location-tip',!showList)
  hide('local',showList);hide('store',showList)
  const list=$('program-list')
  list.replaceChildren()
  if(!showList)return
  const active=activeProgram(state)
  const rank=item=>item===active?0:!item.issue?1:item.preferred?2:3
  for(const item of [...items].sort((a,b)=>rank(a)-rank(b))){
    const row=child(list,'div','wl-program-row')
    row.setAttribute('role','listitem')
    const current=item===active
    row.dataset.status=current?'active':item.issue?'invalid':'available'
    const info=child(row,'div','wl-program-copy')
    const heading=child(info,'b')
    const title=[programSource(item.channel),item.version?'v'+item.version:''].filter(Boolean).join(' · ')
    child(heading,'span','wl-program-label',title)
    if(item.preferred&&!current)child(heading,'span','wl-program-prior','上次选择')
    const name=item.name||'Codex'
    child(info,'small','wl-program-image',name)
    if(item.issue)child(info,'small','wl-program-issue',item.issue)
    if(item.hasPath){
      const path=child(row,'button','wl-text wl-program-path','查看路径')
      path.type='button'
      path.disabled=!!state.busy
      path.title='查看程序位置和数据目录'
      path.setAttribute('aria-label',title+' · '+path.title)
      path.onclick=()=>post('installation-path',item.key)
    }
    if(current||item.issue){
      child(row,'span','wl-program-status',current?'启动版本':'不可用')
    }else{
      const choose=child(row,'button','wl-small wl-program-use','使用')
      choose.type='button'
      choose.disabled=!!state.busy
      choose.setAttribute('aria-label','使用 '+title+' · '+name)
      choose.onclick=()=>post('choose-installation',item.key)
    }
  }
}
bind('show-programs',()=>{showDownloads=false;drawPackages()})
bind('show-downloads',()=>{showDownloads=true;drawPackages()})
bind('program',()=>{
  const program=activeProgram(state)
  if(program?.hasPath)post('installation-path',program.key)
  else installer()
})
function showProgress(step){
  const phases={
    close:['正在等待 Codex 退出',0],
    prepare:['准备安装 Codex',0],download:['正在下载 Codex',0],
    verify:['正在验证安装包',1],extract:['正在解压便携版',2],
    install:['正在安装 Codex',2],check:['正在检测 Codex',3]
  }
  const [title,index]=phases[step.phase]||phases.check
  const target=state.codexTarget
  label('install-title',target&&step.phase==='prepare'?'准备更新 Codex':title)
  label('install-intro',target?'更新至 '+target+' · '+(step.phase==='close'?'不会强制关闭程序':'保留本机对话和项目'):
    step.phase==='download'?'来自 OpenAI 的 Windows x64 官方安装包':'完成检测后将自动进入启动器')
  label('progress-text',step.detail)
  const percent=Number.isFinite(step.percent)?Math.min(100,Math.max(0,step.percent)):null
  label('progress-number',percent===null?'':percent+'%')
  if(percent===null)$('meter').removeAttribute('value')
  else $('meter').value=percent
  hide('steps',!state.packageProgress||step.phase==='close')
  Array.from($('steps').children).forEach((el,i)=>{el.dataset.status=i===index?'current':i<index?'done':'next'})
  hide('stop-download',!step.cancellable)
  label('stop-download',step.phase==='download'?'取消下载':target?'取消更新':'取消安装')
}
function drawPackages(){
  const first=!state.version||!!state.programChoiceRequired,progress=state.packageProgress,working=!!progress||state.probing
  const items=programs(state)
  const showList=!!items.length&&!showDownloads
  const local=state.localVersion
  hide('use-local',items.length||!local||state.channel==='local'&&!first)
  label('local-version',(state.localName||'Codex')+' · '+(local||''))
  label('locate-label',showList?'查找其他版本':first?'已安装 Codex？':state.channel==='local'?'更换本机程序':'使用已有版本')
  for(const id of ['locate-file','locate-folder','use-local','appinstaller','retry-msix','registration-detect','pending'])$(id).disabled=!!state.busy
  hide('installer-restore',!!state.version||!state.shared?.canRestore)
  $('installer-restore').disabled=!!state.busy
  hide('pending',!state.pendingPackage||channel!=='msix')
  const open=(first||showInstaller||!!progress)&&!(state.busy&&state.launcherUpdate)
  hide('main',open);hide('installer',!open)
  $('install').setAttribute('aria-expanded',String(open))
  if(!open)return
  $('installer').dataset.first=String(first)
  $('installer').dataset.programs=String(!working&&!!items.length)
  hide('close-installer',first||working)
  hide('progress',!working)
  hide('install-options',working)
  if(working){
    showProgress(progress||{phase:'check',detail:'正在确认桌面端和命令行程序可用'})
    return
  }
  drawPrograms(items,showList)
  const issue=state.programChoiceRequired?'上次选择的程序不可用，请重新选择或安装。':state.probeIssue
  if(showList){
    label('install-title','选择启动程序')
    label('install-intro',issue||'查看程序位置和数据目录，选择下次启动使用的版本。')
  }else if(first&&!items.length){
    label('install-title',issue?'需要检查 Codex':'连接或安装 Codex')
    label('install-intro',issue||(channel==='msix'?'首次使用推荐 MSIX 版，安装后即可选择账号。':'便携版会解压到本机，安装后即可选择账号。'))
  }else{
    label('install-title','安装与更新')
    label('install-intro','选择要安装或更新的版本')
  }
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
    if(version && state.version && key===state.channel&&state.codexManaged!==false)child(titleLine,'span','','当前')
    else if(first && !version && key==='msix')child(titleLine,'span','','推荐')
    child(row,'small','',version?'v'+version:subtitle)
    child(row,'i')
  }
  const installed=channel==='msix'?state.msix:state.unpacked
  const use=installed&&(channel!==state.channel||first)
  hide('use-package',!!items.length||!use)
  label('use-package',channel==='msix'?'使用 MSIX 版':'使用便携版')
  const offer=codexOffer(state,channel)
  label('start-install',!installed?'安装 Codex':state.codexUpdate?.checking?'正在检查…':offer?'更新 Codex':'检查 Codex 更新')
  label('source',installed?codexStatus(state,channel):'OpenAI 官方来源 · Windows x64 · 自动校验签名')
  for(const id of ['local','store','locate','start-install','use-package','detect','close-installer'])$(id).disabled=state.busy
  if(installed&&state.codexUpdate?.checking)$('start-install').disabled=true
}
bind('install',()=>installer())
bind('close-installer',()=>installer(false))
bind('start-install',()=>{
  if(channel==='msix'?state.msix:state.unpacked)requestCodex(channel)
  else post('install',channel)
})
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
let languageConsent=null
const languageDialogKey=s=>JSON.stringify([s.language,activeProgram(s)?.key,s.programChoiceRequired,s.shared?.mode,s.shared?.pending,!!s.busy,s.toolProgress])
bind('language-apply',()=>{
  const apply=$('language-apply')
  if(apply.disabled)return
  if(apply.value!=='offline'){post('language',apply.value);return}
  const key=languageDialogKey(state)
  $('dialog').dataset.offline='true'
  confirmAction('启用简体中文？',
    (state.language.chinese?'已选简体中文。':'将 Codex 的界面语言设为简体中文。')+
    '下次从 AI Whale 启动器打开 Codex 时，会尝试离线加载内置中文。已打开的 Codex 需要重启，直接打开原版时只使用语言偏好。\n\n'+
    '离线加载为实验功能。启动时通过私有管道加载，不复制程序或对话，也不开放网络调试端口。部分版本可能仍显示英文。',
    '启用简体中文',()=>{if(!apply.disabled&&key===languageDialogKey(state))post('language','offline')})
  languageConsent=key
})
bind('language-option',()=>{
  const option=$('language-option')
  if(!option.disabled&&!$('language-guide').hidden)post('language',option.value)
})
bind('source-code',()=>post('source'))
bind('history-quick',()=>page('history'))
function applyChosenChannel(run){
  if(!state.shared?.firstUse){run();return}
  const privacy=state.mode==='relay'?'继续对话时，相关上下文会发给 AI Whale 并按本机分组计费。':'继续对话时，相关上下文会发给官方服务。'
  confirmAction('共用本机 Codex 目录？','将先备份，再切换到「'+historyScope(state)+'」。原项目和对话留在原处。直接打开 Codex 也会使用此通道。'+privacy+'可在「对话与项目」还原设置。','备份并继续',run,true)
}
bind('history-now',()=>applyChosenChannel(()=>post('history-now')))
bind('history-import',()=>confirmAction('导入旧版对话？','请先退出 Codex。将备份配置并应用「'+historyScope(state)+'」，再从旧版启动器的独立目录导入本机缺少的记录。直接打开 Codex 也会使用切换后的通道。','应用并导入',()=>post('history-import'),true))
const askRestore=()=>confirmAction('还原官方通道？','请先退出 Codex。将恢复官方通道，保留本机新增的对话和项目。其他管理器的通道不会自动恢复。','还原设置',()=>post('shared-restore'))
bind('shared-restore',askRestore)
bind('installer-restore',askRestore)
const switchPhases={preflight:'预检',backup:'备份',sync:'同步对话',index:'更新索引',verify:'校验',recover:'恢复',import:'导入对话',launch:'启动 Codex'}
const switchOutcomes={done:'已完成',partial:'部分生效',failed:'失败',cancelled:'已取消'}
const switchActive=s=>!!(s.switching&&!s.switching.message)
const switchIssue=s=>s.switching?.phase==='partial'||s.switching?.phase==='failed'
let stoppingHistory=false
function stopHistory(){
  if(!$('history-running').open||$('history-stop').disabled)return
  stoppingHistory=true
  $('history-stop').disabled=true
  label('switch-hint','正在停止，请稍候。')
  post('cancel')
}
bind('history-stop',stopHistory)
$('history-running').addEventListener('cancel',e=>{e.preventDefault();stopHistory()})

// The restore action is available even when the installer is the only visible page.
function drawHistoryProgress(s){
  const running=$('history-running'),step=s.switching
  if(!s.historyProgress){
    if(running.open)running.close()
    stoppingHistory=false
    return
  }
  // Reading the recent conversation list has no switch phases. The previous
  // switch result can still be present in that case.
  const active=switchActive(s)
  const locked=active&&!step.canCancel
  const phase=active&&switchPhases[step.phase]
  const measured=phase&&Number.isSafeInteger(step.total)&&step.total>0&&
    Number.isSafeInteger(step.done)&&step.done>=0&&step.done<=step.total
  hide('switch-head',!phase)
  label('switch-phase',phase||'')
  label('history-working',s.historyProgress)
  label('switch-count',measured?step.done+' / '+step.total:'')
  const meter=$('switch-meter')
  meter.hidden=!measured
  if(measured){
    meter.max=step.total
    meter.value=step.done
  }else meter.removeAttribute('value')
  const detail=active&&step.detail!==s.historyProgress?step.detail:''
  label('switch-detail',detail||'')
  hide('switch-detail',!detail)
  running.dataset.locked=String(locked)
  $('history-stop').disabled=locked||stoppingHistory
  label('switch-hint',locked?'此阶段不能取消，请等待完成。':stoppingHistory?'正在停止，请稍候。':'请保持 Codex 关闭。')
  if(!running.open)running.showModal()
}

function drawSwitchResult(s){
  const step=s.switching
  const warning=switchIssue(s)
  const outcome=step?.message&&(!s.shared?.pending||warning)&&switchOutcomes[step.phase]
  hide('switch-result',!outcome)
  label('switch-outcome',outcome||'')
  label('switch-message',outcome?step.message:'')
  $('switch-result').dataset.phase=outcome?step.phase:''
  hide('installer-result',s.version||!outcome)
  label('installer-result',outcome&&!s.version?outcome+' · '+step.message:'')
  $('installer-result').dataset.alert=String(warning)
}
let recent=[],recentPage=0,recentProject='',thread=null
bind('view-home',()=>post('view-home'))
bind('history-list',()=>{if(canReadHistory(state))post('history-list')})
// This picker has no history-open, account selection or import actions.
const diag=$('diagnostic'),choice=$('diag-choice'),source=$('diag-source')
let diagSerial=0,diagPending='',diagPage=0,diagTotal=0,diagFilter=''
let exportMode=false,checkedKey='',reportKey='',diagCode=''
function diagReport(text=''){
  const showing=!!text
  reportKey=showing?checkedKey:''
  label('diag-heading',showing?'匿名故障报告':exportMode?'导出一条对话':'检查一条对话')
  hide('diag-body',showing)
  hide('diag-privacy',showing)
  hide('diag-report-panel',!showing)
  label('diag-report-preview',text)
  label('diag-report-cancel','取消')
}
function diagClear(){
  checkedKey=diagCode=''
  diagReport()
  hide('diag-result',true)
  label('diag-status','');label('diag-run','开始检查')
}
function diagControls(action=''){
  diagPending=action
  const waiting=!!action,previewing=!!reportKey
  for(const name of ['source','reload','filter','search','choice'])$('diag-'+name).disabled=waiting
  for(const name of ['copy','report'])$('diag-'+name).disabled=waiting||!checkedKey||checkedKey!==choice.value
  $('diag-path').disabled=waiting||$('diag-picker').hidden
  $('diag-prev').disabled=waiting||diagPage===0
  $('diag-next').disabled=waiting||(diagPage+1)*50>=diagTotal
  for(const name of ['run','export']){
    $('diag-'+name).disabled=waiting||previewing||!choice.value
    hide('diag-'+name,waiting||previewing)
  }
  hide('diag-close',previewing)
  hide('diag-stop',!['source','page','check','export','save-report'].includes(action))
  $('diag-stop').disabled=false
  label('diag-stop',action==='export'?'取消导出':action==='check'?'取消检查':'取消')
  hide('diag-report-cancel',!previewing||waiting)
  hide('diag-save-report',!previewing||waiting)
  $('diag-save-report').disabled=waiting||!reportKey||reportKey!==choice.value
}
function diagSend(name,value='',hint=''){
  if(diagPending||!diag.open)return
  if(['source','page','check'].includes(name))diagClear()
  label('diag-status',hint)
  diagControls(name)
  bridge.postMessage({action:'diag-'+name,value,serial:++diagSerial})
}
function diagLoad(){
  choice.replaceChildren()
  $('diag-body').scrollTop=0
  hide('diag-picker',true)
  $('diag-filter').value=diagFilter=''
  diagSend('source',source.value,'正在查找本机记录…')
}
let requestedThread=''
function openDiagnostic(exportFirst,id=''){
  if(diag.open)return
  requestedThread=id
  exportMode=exportFirst
  const primary=$(exportMode?'diag-export':'diag-run')
  const secondary=$(exportMode?'diag-run':'diag-export')
  primary.className='wl-primary'
  secondary.className='wl-small'
  primary.parentElement.insertBefore(secondary,primary)
  source.value='current'
  diag.showModal()
  diagLoad()
}
bind('diagnose',()=>openDiagnostic(false))
bind('export-open',()=>openDiagnostic(true))
source.onchange=diagLoad
bind('diag-reload',diagLoad)
bind('diag-path',()=>diagSend('path'))
bind('diag-copy',()=>diagSend('copy'))
bind('diag-export',()=>{if(choice.value)diagSend('export',choice.value,'请选择 Markdown 文件的保存位置。')})
bind('diag-report',()=>{if(checkedKey&&checkedKey===choice.value)diagSend('report',checkedKey,'正在准备匿名报告…')})
bind('diag-save-report',()=>{
  if(reportKey&&reportKey===checkedKey&&reportKey===choice.value)
    diagSend('save-report',reportKey,'请选择匿名报告的保存位置。')
})
function closeReport(){
  diagReport()
  label('diag-status',diagCode)
  diagControls()
  $('diag-report').focus()
}
bind('diag-report-cancel',closeReport)
diag.oncancel=e=>{
  if(reportKey){
    e.preventDefault()
    if(!diagPending)closeReport()
  }
}
bind('diag-stop',()=>{
  $('diag-stop').disabled=true
  post('diag-stop');label('diag-status','正在停止…')
})
bind('diag-run',()=>{if(choice.value)diagSend('check',choice.value,'正在检查…')})
choice.onchange=()=>{diagClear();diagControls()}
function diagFind(page){
  diagFilter=$('diag-filter').value.trim()
  diagSend('page',page+'|'+diagFilter,'正在筛选…')
}
bind('diag-search',()=>diagFind(0))
bind('diag-prev',()=>diagFind(diagPage-1))
bind('diag-next',()=>diagFind(diagPage+1))
$('diag-filter').onkeydown=e=>{if(e.key==='Enter'&&!e.isComposing)diagFind(0)}
$('diag-filter').oninput=()=>{
  diagClear();choice.replaceChildren();diagControls()
  label('diag-status','按回车或点击筛选，重新选择一条对话。')
}
bind('diag-close',()=>diag.close())
diag.onclose=()=>{
  if(diag.open)return
  requestedThread=''
  ++diagSerial;post('diag-close')
  choice.replaceChildren();diagClear();diagControls()
  $('diag-filter').value=diagFilter=''
}
function legacySources(selector,count){
  if(selector.options.length===4+count)return
  const selected=selector.value
  while(selector.options.length>4)selector.remove(4)
  for(let i=0;i<count;i++)selector.add(new Option('旧版 · 独立账号 '+(i+1),String(i)))
  selector.value=selected
}
function diagReceive({serial,kind,body}){
  if(!diag.open||!diagPending||serial!==diagSerial)return
  if(kind==='progress'){
    if(!$('diag-stop').disabled)label('diag-status',body)
    return
  }
  if(kind==='profiles'){legacySources(source,body);return}
  label('diag-status','')
  if(kind==='list'&&['source','page'].includes(diagPending)){
    if(diagPending==='source'&&requestedThread){
      $('diag-filter').value=requestedThread
      requestedThread=''
      diagControls()
      diagFind(0)
      return
    }
    diagPage=body.page;diagTotal=body.total
    choice.replaceChildren(new Option(diagTotal?'按修改时间选择一条对话…':'没有匹配的对话',''))
    for(const x of body.items){
      const tags=[x.archive?'归档':'',x.zip?'压缩':'',x.conflict?'有冲突':''].filter(Boolean)
      choice.add(new Option([x.date,'…'+x.code,...tags].join(' · '),x.key))
    }
    hide('diag-picker',false)
    label('diag-count',diagTotal+' 条'+(diagTotal>50?' · 第 '+(diagPage+1)+' 页':'')+(body.unknown?' · 未识别 '+body.unknown+' 个文件':''))
    if(!diagTotal)label('diag-status',diagFilter?'请更换筛选条件。':'请核对目录。此处只列出本机可识别的记录文件。')
    else if(diagFilter&&diagTotal===1){choice.selectedIndex=1}
  }else if(kind==='result'&&diagPending==='check'&&choice.value){
    checkedKey=choice.value
    for(const field of ['conclusion','advice','raw','index','paging','project'])label('diag-'+field,body[field])
    label('diag-run','重新检查');hide('diag-result',false)
    diagCode='检查代码 · '+body.code
    label('diag-status',diagCode)
  }else if(kind==='report'&&diagPending==='report'&&checkedKey===choice.value&&typeof body==='string'&&body){
    diagReport(body)
  }else if(kind==='notice'||kind==='error'){
    requestedThread=''
    label('diag-status',body)
    if(diagPending==='save-report')label('diag-report-cancel','返回')
  }else return
  diagControls()
  if(kind==='result')$('diag-body').scrollTop=$('diag-body').scrollHeight
  if(kind==='report'){
    $('diag-report-preview').scrollTop=0
    $('diag-report-preview').focus()
  }
}
// The native preview owns the snapshot. Path dialogs use opaque keys only.
const preview=$('preview-dialog'),previewSource=$('preview-source'),previewFilter=$('preview-filter')
const previewList=$('preview-list'),previewBody=$('preview-body')
let previewSerial=0,previewPending='',projectPage=0,threadPage=0,previewTotal=0,projectKey=''
function previewClear(){
  projectKey=''
  threadPage=previewTotal=0
  previewList.replaceChildren()
  for(const id of ['body','nav','actions','detail','search-bar'])hide('preview-'+id,true)
  for(const id of ['count','status','warning','original','candidate','summary'])label('preview-'+id,'')
  label('preview-pick','选择新目录')
}
function previewControls(action=''){
  previewPending=action
  const busy=!!action,cancellable=busy&&action!=='path'
  const page=projectKey?threadPage:projectPage
  for(const id of ['source','reload','filter','search','back','path','pick'])$('preview-'+id).disabled=busy
  for(const row of previewList.querySelectorAll('button'))row.disabled=busy
  hide('preview-stop',!cancellable);hide('preview-reload',cancellable)
  label('preview-stop',action==='source'?'取消扫描':'取消')
  $('preview-stop').disabled=action==='stop'
  $('preview-prev').disabled=busy||page===0
  $('preview-next').disabled=busy||(page+1)*20>=previewTotal
}
function previewSend(action,value='',hint=''){
  if(!preview.open||(previewPending&&action!=='stop'))return
  label('preview-status',hint)
  previewControls(action)
  bridge.postMessage({action:'preview-'+action,value:String(value),serial:++previewSerial})
}
function previewLoad(){
  previewClear()
  projectPage=0
  previewFilter.value=''
  label('preview-reload',previewSource.value==='browse'?'重新选择':'重新扫描')
  previewSend('source',previewSource.value,'正在扫描本机项目…')
}
function previewFind(page){
  previewClear()
  previewSend('page',page+'|'+previewFilter.value.trim(),'正在读取项目列表…')
}
function previewPage(delta){
  if(projectKey)previewSend('threads',projectKey+'|'+(threadPage+delta),'正在读取关联对话…')
  else previewFind(projectPage+delta)
}
bind('preview-open',()=>{
  if(preview.open)return
  previewSource.value='current'
  preview.showModal()
  previewLoad()
})
previewSource.onchange=previewLoad
bind('preview-reload',previewLoad)
bind('preview-stop',()=>{previewClear();previewSend('stop','','正在取消…')})
bind('preview-search',()=>previewFind(0))
previewFilter.onkeydown=e=>{if(e.key==='Enter'&&!e.isComposing)previewFind(0)}
previewFilter.oninput=()=>{
  previewList.replaceChildren()
  hide('preview-body',true);hide('preview-nav',true)
  label('preview-status','按回车或点击筛选，更新项目列表。')
}
bind('preview-prev',()=>previewPage(-1))
bind('preview-next',()=>previewPage(1))
bind('preview-back',()=>previewFind(projectPage))
bind('preview-path',()=>previewSend('path',projectKey))
bind('preview-pick',()=>previewSend('pick',projectKey,'请选择项目的新目录。'))
bind('preview-close',()=>preview.close())
preview.onclose=()=>{
  if(preview.open)return
  previewClear();previewControls()
  previewFilter.value=''
  previewSource.value='current'
  legacySources(previewSource,0)
  bridge.postMessage({action:'preview-close',value:'',serial:++previewSerial})
}
function previewRow(item,detail){
  const row=child(previewList,'button',detail?'wl-preview-thread':'wl-preview-project')
  row.type='button'
  const tags=[]
  if(detail){
    child(row,'b','','…'+item.code+' · '+item.relation)
    if(item.parent)tags.push('父对话 …'+item.parent)
    if(item.children)tags.push('子对话 '+item.children)
    if(item.compressed)tags.push('压缩分片 '+item.compressed)
    if(item.archived)tags.push('已归档')
    row.setAttribute('aria-haspopup','dialog')
    row.onclick=()=>previewSend('path',item.key)
  }else{
    child(row,'b','',item.label)
    tags.push(item.status,item.count+' 条对话')
    row.onclick=()=>previewSend('select',item.key,'正在核对项目与关联对话…')
  }
  const issue=detail?item.issue:item.conflicts?item.conflicts+' 项冲突':''
  if(tags.length||issue){
    const meta=child(row,'small','',tags.join(' · '))
    if(issue)child(meta,'span','wl-preview-alert',(tags.length?' · ':'')+issue)
  }
  child(row,'span','',detail?'查看路径 ›':'预览 ›')
}
function previewReceive({serial,kind,body}){
  if(!preview.open||serial!==previewSerial||!previewPending)return
  if(kind==='progress'){label('preview-status',body);return}
  if(kind==='profiles'){legacySources(previewSource,body);return}
  if(kind==='error'||kind==='notice'){
    if(kind==='error'||previewPending==='source'||previewPending==='stop')previewClear()
    label('preview-status',body)
    previewControls()
    return
  }
  const detail=kind==='detail'
  if(!detail&&kind!=='list')return
  previewClear()
  previewTotal=body.total
  if(detail){
    projectKey=body.key
    threadPage=body.page
    label('preview-original',[body.label,body.status].join(' · '))
    label('preview-candidate',body.candidate?[body.candidate,body.candidateStatus].filter(Boolean).join(' · '):'尚未选择')
    label('preview-pick',body.candidate?'重选目录':'选择新目录')
    label('preview-summary','直接关联 '+body.affected+' 条 · 父子关联 '+body.related+' 条 · 压缩分片 '+body.compressed+' 个 · 已归档 '+body.archived+' 条')
    label('preview-warning',[body.conflicts?body.conflicts+' 项冲突':'',...body.warnings].filter(Boolean).join('\n'))
  }else{
    projectPage=body.page
    label('preview-warning',[body.unknown?body.unknown+' 个文件未识别':'',body.warning].filter(Boolean).join('\n'))
  }
  hide('preview-actions',!detail);hide('preview-detail',!detail);hide('preview-search-bar',detail)
  hide('preview-body',false);hide('preview-nav',!body.total)
  previewList.setAttribute('aria-label',detail?'关联对话':'项目列表')
  for(const item of body.items)previewRow(item,detail)
  if(!body.total)child(previewList,'p','',detail?'没有可列出的对话。':previewFilter.value.trim()?'未找到匹配的项目，请更换筛选条件。':'未找到可识别的项目，请核对记录目录。')
  label('preview-count',body.total+(detail?' 条对话':' 个项目')+' · 第 '+(body.page+1)+' / '+Math.max(1,Math.ceil(body.total/20))+' 页')
  previewBody.scrollTop=0
  previewControls()
}
const currentRoute=s=>s.shared?.pending?'待还原':({direct:'官方',relay:'AI Whale',external:'其他配置'})[s.shared?.mode]||'未确认'
const switchable=s=>!s.identity||!!s.identity.supportsSwitching
// A client may expose the one active account's ID without supporting a switch.
const selectedId=s=>s.identity?.singleAccount&&s.identity.verified&&s.verified&&s.selected===s.identity.activeId?'':s.selected||''
const missingChoice=s=>!!(s.identity&&selectedId(s)&&(!s.verified||!switchable(s)||!s.profiles.some(p=>p.id===s.selected)))
function historyScope(s){
  if(s.mode==='relay')return 'AI Whale'
  if(missingChoice(s))return '账号待核对'
  const selected=s.profiles.find(p=>p.id===selectedId(s))
  const summary=selected?selected.summary:s.identity?.verified?s.defaultSummary:null
  return [selected?.title||'本机 Codex',summary?.workspace].filter(Boolean).join(' · ')
}
const usageState=s=>s.usage?.state||(s.account?'ready':'idle')
const needsLogin=s=>!s.connected||['revoked','expired'].includes(usageState(s))
const freshUsage=s=>!needsLogin(s)&&usageState(s)==='ready'
const canChooseGroup=s=>freshUsage(s)&&(!s.usage||s.usage.canChange===true)
// A missing text tier can be fixed on the home screen. Never bypass canApply.
function needsTier(s){
  const a=relayAccount(s)
  return !!a&&!s.shared?.pending&&canChooseGroup(s)&&allowed(a).length>0&&
    !a.groups.some(g=>g?.id===a.group_id)
}
function clearTierTip(){
  hide('tier-tip',true)
  $('details').removeAttribute('aria-describedby')
}
function guideTier(){
  const button=$('details')
  hide('tier-tip',false)
  button.setAttribute('aria-describedby','wl-tier-tip')
  button.focus({preventScroll:true})
}
$('details').addEventListener('blur',clearTierTip)
function canApply(s){
  if(s.mode!=='relay')return !!s.verified&&!missingChoice(s)
  if(!freshUsage(s)||!s.account?.enabled||s.usage&&!s.usage.canLaunch)return false
  const group=allowed(s.account).find(g=>g.id===s.account.group_id)
  return !!group&&(group.subscription===true||group.subscription===false&&s.account.balance>0)
}
const canReadHistory=s=>!!s.version&&!s.programChoiceRequired&&canApply(s)&&!s.shared?.pending&&(s.mode==='relay'||s.identity?.canResume!==false)
function filterProjects(){
  const box=$('recent-filters')
  box.replaceChildren()
  recentProject=''
  const names=[...new Set(recent.map(t=>t.project).filter(Boolean))]
  if(!names.length)return
  for(const name of ['',...names]){
    const btn=child(box,'button','',name||'全部')
    btn.type='button';btn.title=btn.textContent
    pressed(btn,!name)
    btn.onclick=()=>{
      recentProject=name
      for(const b of box.children)pressed(b,b===btn)
      recentPage=0;drawRecent()
    }
  }
  box.scrollLeft=0
}
function clearThread(){
  thread=null
  for(const id of ['title','project','notice'])label('thread-'+id,'')
}
const threadReady=()=>thread&&!state.busy&&!$('recent-dialog').hidden&&canReadHistory(state)
bind('thread-open',()=>{
  if(!threadReady())return
  post('history-open',thread.id)
  closeRecent()
})
for(const id of ['check','export'])bind('thread-'+id,()=>{
  if(!threadReady()||!/^([a-f0-9]{8}-)([a-f0-9]{4}-){3}[a-f0-9]{12}$/i.test(thread.id))return
  const selected=thread.id
  endSheet()
  openDiagnostic(id==='export',selected)
})
function drawRecent(){
  if($('recent-dialog').hidden)return
  const keyword=$('recent-search').value.toLowerCase().trim()
  const hits=recent.filter(t=>(!recentProject||t.project===recentProject)&&
    (!keyword||[t.title,t.project].some(v=>v?.toLowerCase().includes(keyword))))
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
    row.disabled=!!state.busy||!canReadHistory(state)
    child(row,'b','',item.title)
    child(row,'time','',item.project||'本机对话')
    child(row,'span','',item.date)
    row.setAttribute('aria-haspopup','dialog')
    row.onclick=()=>{
      if(state.busy||$('recent-dialog').hidden||!row.isConnected||!canReadHistory(state))return
      thread=item
      label('thread-title',item.title)
      label('thread-project',[item.project,item.date].filter(Boolean).join(' · '))
      label('thread-notice','用「'+historyScope(state)+'」继续。发送消息时，相关上下文会交给该服务商处理。')
      for(const id of ['check','export','open'])$('thread-'+id).disabled=false
      showSheet('thread')
    }
  }
}
bind('recent-close',closeRecent)
bind('recent-prev',()=>{recentPage--;drawRecent()})
bind('recent-next',()=>{recentPage++;drawRecent()})
$('recent-search').oninput=()=>{recentPage=0;drawRecent()}
function closeRecent(){
  if($('recent-dialog').hidden)return
  if(sheet.dataset.view==='thread')endSheet()
  hide('recent-dialog',true);hide('recent-close',true);hide('history-list',false)
  recent=[];recentPage=0;recentProject=''
  $('recent-filters').replaceChildren()
  $('recent-search').value=''
  $('recent-list').replaceChildren()
  label('recent-scope','')
  post('history-dismiss')
}
bind('scan',()=>{if(markets)drawMarkets(null);else requestMarket('scan')})
bind('market-rescan',()=>requestMarket('scan'))
bind('update',()=>showSheet('version'));bind('check',()=>post('check'));bind('releases',()=>post('releases'))
const updatePanel=$('launcher-update'),launcherVersion=$('update').textContent
const separateRelease=s=>s.portable===false&&launcherVersion.includes('-beta.')
const updatePhases={prepare:'正在核对版本',fallback:'正在切换备用线路',download:'正在下载更新',verify:'正在验证更新包',install:'正在准备安装',restart:'正在准备重启'}
let stoppingUpdate=false,updateOrigin='launch'
function enterUpdate(){
  updateOrigin=pages.find(id=>!$(id).hidden)||'launch'
  page('launch')
  hide('main',false);hide('installer',true)
  $('main').dataset.updating=''
  $('top').inert=$('bottom').inert=$('mascot').inert=true
  hide('home-update',true)
  hide('codex-notice',true)
  updatePanel.hidden=false
}
function leaveUpdate(){
  updatePanel.hidden=true
  stoppingUpdate=false
  delete $('main').dataset.updating
  $('top').inert=$('bottom').inert=$('mascot').inert=false
  whaleLogo.endMeter()
  page(updateOrigin)
  if(!$('main').hidden){
    const trigger=updateOrigin==='tools'?'apply-update':updateOrigin==='history'?'upgrade':'home-update'
    if(!$(trigger).hidden)$(trigger).focus({preventScroll:true})
  }
}
function drawLauncherUpdate(step){
  const {phase,received,total}=step
  const entering=updatePanel.hidden
  if(entering)enterUpdate()
  const download=phase==='download',meter=$('update-meter')
  const done=Number.isSafeInteger(received)&&received>=0?received:0
  const measured=download&&Number.isSafeInteger(total)&&total>0&&done<=total
  const complete=['verify','install','restart'].includes(phase)
  const value=complete?1:measured?done/total:null
  whaleLogo.meter(value)
  const mb=n=>(n/1048576).toFixed(1)+' MB'
  const separate=separateRelease(state)
  const version=state.latest?launcherVersion+' → '+state.latest:launcherVersion
  label('update-target',version)
  $('update-target').title=version
  // The host owns the cancellation boundary. A late reply may have already committed.
  if(!step.cancellable)stoppingUpdate=false
  const title=stoppingUpdate?'正在取消更新':updatePhases[phase]
  if($('update-phase').textContent!==title)label('update-phase',title)
  label('update-percent',value===null?'':complete?'100%':Math.floor(100*done/total)+'%')
  if(value!==null){
    meter.max=complete?1:total
    meter.value=complete?1:done
  }else meter.removeAttribute('value')
  const detail=download?(measured?mb(done)+' / '+mb(total):'已下载 '+mb(done)):
    phase==='restart'?'即将退出当前启动器':phase==='install'?'等待更新程序就绪':phase==='verify'?'检查文件完整性':phase==='fallback'?'将从 GitHub 重新下载':'检查发布签名'
  label('update-bytes',detail)
  label('update-hint',stoppingUpdate?'正在停止更新，当前版本将保留。':separate?'将单独安装并打开正式版，保留当前测试版。':
    '验证通过后将自动安装并重新打开启动器。')
  const cancel=$('stop-update')
  const hadFocus=cancel===document.activeElement
  cancel.hidden=!step.cancellable
  cancel.disabled=cancel.hidden||stoppingUpdate
  if(entering||hadFocus&&cancel.disabled)$('update-phase').focus({preventScroll:true})
}
// Each row is a band of light in the shoal. Offset the tail after the body.
function prepareTide(){
  const tide=$('tide'),strip=tide.querySelector('g')
  const bands=[
    '    1       3',
    '  24532   1 42',
    ' 35654322433',
    '244323 21  24',
    '  21 32      2',
    '       1'
  ]
  const colors=['','#1965b7','#157fd2','#239bec','#35bcf7','#62dcff','#9eeeff']
  for(let frame=0;frame<16;frame++){
    const phase=frame*Math.PI/8
    const paths={}
    bands.forEach((line,y)=>{
      for(let x=0;x<line.length;x++){
        if(line[x]===' ')continue
        const wave=Math.sin(phase-x*.29)
        const ink=Math.min(6,Math.max(1,+line[x]+Math.round(.75*wave)))
        const row=frame*8+y+1+Math.round(Math.max(0,x-6)*.14*wave)
        paths[ink]=(paths[ink]||'')+'M'+x+' '+row+'h1v1h-1Z'
      }
    })
    for(const [ink,d] of Object.entries(paths)){
      const path=document.createElementNS(strip.namespaceURI,'path')
      path.setAttribute('fill',colors[ink])
      path.setAttribute('d',d)
      strip.append(path)
    }
  }
  // Thin currents sit below the pixel silhouette, clear of the headline.
  const current=tide.querySelector('.wl-current')
  for(let i=0;i<7;i++){
    const line=document.createElementNS(current.namespaceURI,'path')
    line.setAttribute('d','M0 29 C110 '+(3+i*6)+' 150 '+(86-i*5)+' 260 47 S395 '+(5+i*5)+' 500 '+(43-i*2))
    line.setAttribute('stroke',i%2?'#67dcff':'#a0f4ff')
    line.setAttribute('stroke-width',i===0?'.95':'.62')
    line.setAttribute('opacity',i===0?'.55':'.32')
    current.append(line)
  }
  // Scatter small glints over a slower layer of larger, dimmer tiles.
  for(let i=0;i<88;i++){
    const dot=child(tide,'i','')
    dot.style.left=(i*61.803%102-3)+'%'
    dot.style.top=((i*37+i*i*1.3)%103-5)+'%'
    dot.style.setProperty('--size',(i%4===0?9+i%6:3+i%5)+'px')
    dot.style.animationDelay=-(i*2.37%12)+'s'
  }
}
function drawUpdate(s){
  const separate=separateRelease(s),available=!!s.latest
  const info=separate?'单独安装正式版，保留测试版':'自动安装并重启启动器'
  if(available&&$('home-version').textContent!==s.latest){
    if(!$('home-version').textContent)prepareTide()
    label('home-version',s.latest)
    if(!$('launch').hidden)$('screen').scrollTop=0
  }
  const detail=separate?'单独安装正式版，保留测试版':'自动安装并重新打开 AI Whale 启动器'
  if($('home-detail').textContent!==detail)label('home-detail',detail)
  const updating=!!(s.busy&&(s.launcherUpdate||!updatePanel.hidden))
  hide('home-update',!available||updating)
  hide('banner',!available)
  hide('update',available)
  hide('check',available)
  hide('apply-update',!available)
  label('upgrade-target',s.latest)
  hide('upgrade-beta',!separate)
  label('update-label',(s.portable?'便携版':'安装版')+' · '+(available?s.latest+' · '+info:s.updateLabel))
  for(const id of ['home-update','upgrade','apply-update']){
    $(id).title='更新至 '+s.latest+' · '+info
    $(id).disabled=!!s.busy||!!s.checking||!available
  }
  for(const id of ['update','check'])$(id).disabled=!!s.checking||!!s.busy
  if(s.busy&&s.launcherUpdate)drawLauncherUpdate(s.launcherUpdate)
  else if(!s.busy&&!updatePanel.hidden)leaveUpdate()
}
function startUpdate(){
  if(!state.latest||state.busy||state.checking||!updatePanel.hidden)return
  drawLauncherUpdate({phase:'prepare',cancellable:true})
  post('download')
}
function stopUpdate(){
  if(updatePanel.hidden||$('stop-update').disabled)return
  stoppingUpdate=true
  $('stop-update').disabled=true
  label('update-phase','正在取消更新')
  label('update-hint','正在停止更新，当前版本将保留。')
  $('update-phase').focus({preventScroll:true})
  post('cancel')
}
bind('upgrade',startUpdate);bind('apply-update',startUpdate)
bind('home-update',startUpdate)
bind('stop-update',stopUpdate)
bind('refresh',()=>post('refresh'));bind('devices',()=>post('devices'));bind('limits',()=>post('limits'))
bind('copy-device',()=>post('copy-device'))
bind('recharge',()=>confirmAction('前往安全收银台？','请确认浏览器当前登录的是 '+(state.account.email||state.account.name||'同一个站内账号')+'。付款后返回启动器，将自动刷新余额。','打开收银台',()=>post('recharge'),true))
const logout=()=>confirmAction('撤销本机授权？','当前电脑将无法再发起新的 AI Whale 请求。已开始的请求仍会结算，其他设备不受影响。'+(state.video?.canPoll?'\n本机将无法再查询视频，请先保存需要的成片。':''),'撤销并退出',()=>post('logout'))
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
  if(state.latest)return Math.min(8,Math.max(1,Math.floor((innerHeight-(innerHeight<540?350:410))/65)))
  if(innerHeight<500)return 2
  return Math.min(8,Math.max(3,Math.floor((innerHeight-338)/65)))
}
function drawProfiles(){
  const box=$('list')
  box.replaceChildren()
  const auth=state.identity
  const profiles=switchable(state)?state.profiles:[]
  const actual=!auth||auth.verified?state.defaultSummary:null
  const items=[{id:'',title:'本机 Codex',summary:actual},...profiles]
  if(!profiles.length){manage=false;editing=''}
  const target=auth?'启动账号 · '+historyScope(state):'ChatGPT 账号'
  label('target',target)
  $('target').title=target
  label('account-count',profiles.length?'已保存 '+profiles.length:'')
  const known=[actual?.email,actual?.workspace].filter(Boolean).join(' · ')
  const help=!auth?'本机登录由 Codex 管理。旧版账号需在浏览器重新授权一次。':
    auth.verified?'当前官方登录 · '+(known||'已确认本机登录'):auth.issue||'尚未确认当前官方登录'
  label('official-help',help)
  $('official-help').title=help
  $('official-help').dataset.verified=String(!!auth?.verified)
  hide('add',!switchable(state))
  const current=officialAccounts.nativeAuthSelection({selection:{mode:'account',accountRef:selectedId(state)}})
  const currentInList=auth?.activeId&&profiles.some(p=>p.id===auth.activeId)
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
  hide('manage',!profiles.length)
  label('manage',manage?'完成':'管理')
  pressed($('manage'),manage)
  hide('official-wait',!state.authTitle)
  hide('alias',!editing)
  hide('list',!!state.authTitle||!!editing)
  hide('official-actions',!!state.authTitle || !state.version || !!editing)
  label('official-title','正在登录「'+state.authTitle+'」')
  hide('official-login',!!state.verified||!!auth?.verified)
  label('official-login','浏览器登录 ↗')
  for(const item of items.slice(accountPage*size,(accountPage+1)*size)){
    const row=child(box,'div','wl-profile-row cx-row cx-row-clickable')
    const b=child(row,'button','wl-profile cx-row-main')
    b.type='button'
    const identity='account:'+item.id
    const selected=current===identity
    const confirmed=!!auth?.verified && (item.id?item.id===auth.activeId:!currentInList)
    const {email,workspace,plan}=item.summary||{}
    const title=officialAccounts.savedAuthLabel({id:item.id,name:item.title,email,workspaceId:workspace})+(item.id?'':' · 跟随 Codex 当前登录')
    b.title=title
    pressed(b,selected)
    if(selected)row.dataset.selected='true'
    child(b,'span','wl-avatar cx-row-icon',Array.from(item.title)[0])
    const user=child(b,'span','cx-row-copy')
    const line=child(user,'span','cx-row-title')
    child(line,'strong','',item.title)
    if(plan)child(line,'span','wl-plan cx-badge',plan)
    const details=[email,workspace].filter(Boolean).join(' · ')
    const fallback=selected?(confirmed?'已登录 ChatGPT':'启动时确认官方登录'):'切换时确认登录'
    const follow=auth?.singleAccount?'当前版本仅支持本机登录':'跟随当前登录'
    child(user,'span','cx-row-detail',item.id?details||fallback:follow+(details?' · '+details:''))
    const mark=!auth?(selected?'已选中':'选择'):
      confirmed?(missingChoice(state)?'使用当前登录':'当前登录'):selected?(item.id?'待应用':auth.verified?'启动使用':'待确认'):'选择'
    const status=child(b,'span','wl-status',mark)
    status.dataset.tone=confirmed?'ok':selected?'target':''
    b.setAttribute('aria-label',[title,plan,mark].filter(Boolean).join(' · '))
    b.disabled=state.busy
    if(auth&&!switchable(state)&&!selectedId(state)){
      b.setAttribute('aria-disabled','true')
      row.classList.remove('cx-row-clickable')
    }
    b.onclick=()=>{
      if(b.getAttribute('aria-disabled')==='true')return
      const chosen=officialAccounts.loginIdentityArgs(identity)
      if(chosen.kind==='account'){if(!manage)endSheet();post('select',chosen.accountRef)}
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
function allowed(a){
  if(!Array.isArray(a.groups))return []
  return [3,6,25].flatMap(id=>{
    const entries=a.groups.filter(g=>g?.id===id)
    return entries.length===1&&typeof entries[0].subscription==='boolean'?entries:[]
  })
}
const groupRate=g=>Number.isFinite(g.rate)&&g.rate>=0?g.rate+'×':'—'
function pickRow(box,id,selected,title,hint,icon='',extra=''){
  const b=child(box,'button','wl-item wl-choice')
  b.type='button'
  b.dataset.value=id
  pressed(b,selected)
  if(icon){
    const badge=child(b,'span','wl-tone')
    badge.dataset.tier=icon
    badge.append(glyph(icon))
  }
  const copy=child(b,'span','wl-copy')
  child(copy,'b','',title)
  if(hint)child(copy,'small','group-name',hint)
  if(extra)child(b,'strong','',extra)
  if(selected)b.append(glyph('check'))
  return b
}
function drawGroups(a){
  const box=$('tiers')
  const restore=box.contains(document.activeElement)?document.activeElement.dataset.value:null
  box.replaceChildren()
  const groups=allowed(a),ready=canChooseGroup(state)
  if(!groups.length)child(box,'small','','当前没有可用分组')
  for(const g of groups){
    const selected=a.group_id===g.id
    const rate=groupRate(g)
    const b=pickRow(box,g.id,selected,levelNames[g.id],g.name,levelIcons[g.id],rate)
    b.classList.add('wl-tier')
    if(g.subscription)child(b.querySelector('.wl-copy'),'small','wl-subscription','订阅额度')
    b.disabled=!!state.busy||!ready
    b.title=g.name+' · '+(g.subscription?'订阅':'余额')+' · 当前文本倍率 '+rate+'，按实际用量计费'
    b.onclick=()=>{
      if(!b.isConnected||!sheet.open||sheet.dataset.view!=='groups'||state.busy||
         a!==relayAccount(state)||!canChooseGroup(state))return
      endSheet()
      // Only the native reply advances the selected tier. No optimistic charge or retry.
      if(!selected)post('group',g.id)
    }
    if(restore===String(g.id)&&!b.disabled)b.focus({preventScroll:true})
  }
  hide('groups-refresh',ready&&groups.length>0)
  $('groups-refresh').disabled=$('refresh').disabled
}
// Show timestamps in local time. Only the site knows its billing day.
function localTime(value,withYear=false){
  if(!value)return ''
  const t=new Date(value)
  if(!Number.isFinite(t.valueOf()))return ''
  const pad=n=>String(n).padStart(2,'0')
  return (withYear?t.getFullYear()+'/':'')+pad(t.getMonth()+1)+'/'+pad(t.getDate())+' '+pad(t.getHours())+':'+pad(t.getMinutes())
}
function usageHint(s){
  if(needsLogin(s))return '请先登录 AI Whale'
  if(s.usage?.issue)return s.usage.issue
  if(!freshUsage(s))return usageState(s)==='loading'?'正在核对余额和本机分组…':'请刷新账户后再试'
  const group=s.account&&allowed(s.account).find(g=>g.id===s.account.group_id)
  if(!group)return '请先选择本机分组'
  if(!s.account.enabled)return '本机暂不可用，请核对授权、分组或限额'
  if(!group.subscription){
    if(!Number.isFinite(s.account.balance))return '共享余额暂不可用，请刷新账户'
    if(s.account.balance<=0)return '共享余额不足，请充值或选择可用订阅'
  }
  return '请刷新账户并核对本机分组'
}
const imageNames=new Map([
  ['','自动选择'],
  ['gpt-image-2.6-sunburst','GPT Image 2.6 Sunburst'],['gpt-image-2.6-flare','GPT Image 2.6 Flare'],
  ['gpt-image-2.5-sunburst','GPT Image 2.5 Sunburst'],['gpt-image-2.5-flare','GPT Image 2.5 Flare'],
  ['gpt-image-2','GPT Image 2']
])
const imageOffer=s=>s.mode==='relay'&&s.account&&!needsLogin(s)&&typeof s.usage?.scope==='string'&&s.usage.scope?s.image:null
const imageModels=i=>[...imageNames.keys()].filter(m=>m&&Array.isArray(i.models)&&i.models.includes(m))
const imageDefault=i=>!!i?.defaultOn&&!i.enabled&&i.available&&!i.personalSkill&&imageModels(i).length>0
const autoName=models=>models.length?'自动 · '+imageNames.get(models[0]).replace(/^GPT Image /,''):'自动选择'
const imageConflict=i=>i.personalSkill&&!i.reviewed
const localImageNotice='从启动器打开 Codex 时，独立助手会在后台等待结果，原图直存本机。关闭生图或切回官方后，助手不再接新任务，已发出的请求仍会将结果保存到原目录。重启电脑后，需从启动器再次打开 Codex 才能接新任务。\n若断网或关机，可能已扣费却无法找回图片。请先核对用量，避免重复提交。'
const imageDialogKey=s=>JSON.stringify([s.usage?.scope,s.busy,s.shared?.pending,imageOffer(s)])
const imageReady=s=>!!imageOffer(s)&&!s.busy&&freshUsage(s)
const imageSelectable=s=>imageReady(s)&&!s.shared?.pending&&s.image.available&&imageModels(s.image).length>0
let imageDraft=null,imageConsent=null
function imageConfirm(title,detail,accept,fn){
  const key=imageDialogKey(state)
  $('dialog').dataset.image='true'
  confirmAction(title,detail,accept,()=>{
    if(imageReady(state)&&key===imageDialogKey(state))fn()
  },true)
  imageConsent=key
}
function confirmImageChannel(model){
  if(model&&!imageModels(state.image).includes(model))return
  imageConfirm('使用 AI Whale 生图？','已检测到个人生图 Skill。AI Whale 将使用本机图片密钥，按图片分组从共享余额扣费。原 Skill 会保留，请勿为同一张图重复调用。'+(state.image.enabled?'\n'+localImageNotice:''),'使用 AI Whale',()=>post('image-confirm',model))
}
function confirmLocalImage(model){
  const i=state.image
  if(model&&!imageModels(i).includes(model))return
  const group=i.groupName?'「'+i.groupName+'」':''
  const key=i.enabled?'沿用本机已有的图片密钥。':'首次开启会为本机创建独立图片密钥。'
  imageConfirm(i.enabled?'确认本机直存？':'开启本机 AI 生图？',key+'生图按图片分组'+group+'计费，与对话共用账号余额。下次启动 Codex 后使用「'+(model?imageNames.get(model):autoName(imageModels(i)))+'」。\n'+localImageNotice,
    imageConflict(i)?'下一步':i.enabled?'确认直存':'开启生图',()=>imageConflict(i)?confirmImageChannel(model):post('image-enable',model))
}
bind('image-choose',()=>{
  const i=state.image
  if(!imageSelectable(state)||!i.enabled)return
  if(imageConflict(i))confirmImageChannel(chosenModel(i))
  else if(i.needsConsent)confirmLocalImage(chosenModel(i))
})
bind('image-toggle',()=>{
  if(!imageReady(state))return
  const i=state.image
  if(imageDefault(i)){post('image-disable');return}
  if(i.enabled){
    imageConfirm('关闭本机生图？','后台助手将停止接收新任务。已发出的请求仍可能计费，结果会保存到原目录。请保持联网，等待图片保存完成。对话和已保存的原图不受影响。','关闭生图',()=>post('image-disable'))
    return
  }
  if(!imageSelectable(state))return
  confirmLocalImage(chosenModel(i))
})
const chosenModel=i=>imageDraft?.key===imageDialogKey(state)?imageDraft.model:i.model||''
bind('image-prepare',()=>{
  preparingModel=!preparingModel
  drawImage(state)
})
function pickImageModel(model){
  const i=imageOffer(state)
  if(!i||!imageSelectable(state)||!sheet.open||sheet.dataset.view!=='image'||
      (model&&!imageModels(i).includes(model)))return
  if(imageDefault(i)){
    if(model)confirmLocalImage(model)
    else endSheet()
    return
  }
  if(!i.enabled||imageConflict(i)||i.needsConsent){
    imageDraft={key:imageDialogKey(state),model}
    preparingModel=false
    drawImage(state)
    $(i.enabled?'image-choose':'image-toggle').focus()
    return
  }
  endSheet()
  if(model!==(i.model||''))post('image-model',model)
}
function drawImage(s){
  const i=imageOffer(s),section=$('image'),toggle=$('image-toggle'),box=$('image-model')
  const restore=box.contains(document.activeElement)?document.activeElement.dataset.value:undefined
  section.hidden=!i
  box.replaceChildren()
  if(!i){
    imageDraft=null
    preparingModel=false
    toggle.setAttribute('aria-checked','false')
    toggle.disabled=true
    for(const id of ['image-status','image-detail','image-issue','image-draft'])label(id,'')
    section.removeAttribute('title')
    toggle.removeAttribute('title')
    return
  }
  const models=imageModels(i),enabled=!!i.enabled,review=enabled&&i.available&&(imageConflict(i)||i.needsConsent)
  const pending=imageDefault(i),on=enabled||pending
  const canChoose=imageSelectable(s)
  if(imageDraft&&imageDraft.key!==imageDialogKey(s))imageDraft=null
  const selected=chosenModel(i)
  const invalid=!!selected&&!models.includes(selected)
  const listVisible=(on||invalid||preparingModel)&&(!review||invalid)
  hide('model-options',!listVisible)
  hide('image-prepare',on||invalid||!canChoose)
  label('image-draft',imageNames.get(selected)?.replace(/^GPT Image /,'')||'')
  $('image-prepare').setAttribute('aria-expanded',String(preparingModel))
  label('model-caption',enabled||pending?'下次启动时使用':'开启生图后使用')
  const options=['',...models]
  if(invalid)options.push(selected)
  for(const model of options){
    const unavailable=model&&!models.includes(model)
    const title=unavailable?'原模型不可用':imageNames.get(model)
    const hint=model||!models.length?'':'优先使用 '+imageNames.get(models[0]).replace(/^GPT Image /,'')
    const b=pickRow(box,unavailable?'unavailable':model,model===selected,title,hint)
    b.disabled=!canChoose||!!unavailable
    b.onclick=()=>{if(b.isConnected&&!b.disabled&&!$('model-options').hidden)pickImageModel(model)}
    if(restore===model&&!b.disabled)b.focus({preventScroll:true})
  }
  label('image-choose',imageConflict(i)?'选择通道':'确认直存')
  hide('image-choose',!review||invalid)
  $('image-choose').disabled=!review||!canChoose||invalid
  toggle.disabled=enabled?!imageReady(s):!canChoose||invalid
  toggle.setAttribute('aria-checked',String(on))
  toggle.title=on?'关闭本机 AI 生图':'开启本机 AI 生图'
  section.dataset.enabled=String(on)
  let issue=i.issue
  if(!issue){
    if(enabled&&i.canReadLocal&&!i.available&&!invalid&&!review)issue='仅可查询本机任务'
    else if(!i.available||!models.length)issue='图片分组暂不可用'
    else if(invalid)issue='请选择可用的模型'
    else if(review)issue='检测到个人生图 Skill'
    else if(enabled&&!i.canSubmit)issue=i.canReadLocal?'仅可查询本机任务':'暂不能提交图片'
    else if(!enabled&&imageConflict(i))issue='已保留个人生图 Skill'
  }
  const status=!freshUsage(s)?'待刷新':review?'待确认':issue?'受限':pending?'启动时开启':!enabled?'未开启':i.applied?'已启用':'下次启动生效'
  const detail='生成和编辑的图片直接保存到本机。'
  section.dataset.issue=String(!!issue)
  section.title=[status,issue||detail,i.groupName].filter(Boolean).join(' · ')+(i.available?'\n'+localImageNotice:'')
  label('image-status',status)
  label('image-detail',detail)
  label('image-issue',!freshUsage(s)?'请刷新账户后再试。':issue||'')
  hide('image-attention',!review&&!issue&&freshUsage(s))
}
const videoOffer=s=>relayAccount(s)&&s.usage?.scope?s.video:null
const videoReady=s=>!!videoOffer(s)&&freshUsage(s)&&s.video.ready&&!s.busy
const videoDialogKey=s=>{
  const v=videoOffer(s)
  return JSON.stringify([s.usage?.scope,s.busy,s.shared?.pending,v?.enabled,v?.available,v?.consent,v?.models,v?.references,v?.uploads,v?.runningHubUploads])
}
let videoConsent=null,videoListKey='',videoScope=''
function enableVideo(enable){
  if(!videoReady(state)||enable&&(!state.video.available||state.shared?.pending))return
  const key=videoDialogKey(state)
  const text=enable?
    '视频与对话、生图共用余额，暂不支持单独限额。确认生成后才会提交提示词并冻结预估金额，最终按实际用量结算，可能需要补款。':
    '关闭后不能创建新视频。已提交的任务仍会处理和结算，仍可在此查看或下载。对话和生图不受影响。'
  confirmAction(enable?'允许这台电脑生成视频？':'关闭视频生成？',text,enable?'确认开启':'关闭视频',()=>{
    if(videoReady(state)&&key===videoDialogKey(state))post(enable?'video-enable':'video-disable')
  },true)
  videoConsent=key
}
bind('video-toggle',()=>enableVideo(!state.video?.enabled))
bind('video-reconnect',()=>enableVideo(true))
function drawVideo(s){
  const v=videoOffer(s),box=$('video-jobs')
  for(const id of ['quick-video','quick-video-toggle','wallet-video'])hide(id,!v)
  if(!v){
    box.replaceChildren();videoListKey='';videoScope=''
    $('video-guide').open=false;$('video-options').open=false
    label('video-materials','')
    label('video-models','');label('video-status','');label('video-count','');label('wallet-video-state','')
    return
  }
  const ready=videoReady(s),jobs=Array.isArray(v.tasks)?v.tasks:[]
  const active=jobs.filter(job=>['running','queued','confirming','download'].includes(job.state)).length
  const status=!v.enabled?'已关闭':!v.available?'暂停服务':!v.consent?'待确认':v.applied?'已连接':'待重启'
  $('quick-video').title='AI 视频 · '+status+(active?' · '+active+' 个进行中':'')
  $('quick-video').setAttribute('aria-label',$('quick-video').title)
  $('quick-video').dataset.live=active?'working':v.applied?'ready':'off'
  $('quick-video-toggle').setAttribute('aria-checked',String(!!v.enabled))
  $('quick-video-toggle').disabled=!ready||!v.enabled&&(!v.available||!!s.shared?.pending)
  $('quick-video-toggle').title=$('quick-video').title
  $('quick-video-toggle').setAttribute('aria-label',$('quick-video').title)
  label('wallet-video-state',active?active+' 个进行中':status)
  label('video-status',!freshUsage(s)?'请先刷新 AI Whale 账户':!v.available?'新任务暂未开放，可查看已有任务':
    !v.enabled?'默认关闭，每次提交都需要你确认':
    !v.consent?'请重新核对本机授权':!v.applied?'下次通过 AI Whale 启动 Codex 时生效':
    !v.canSubmit?'暂时不能提交，请检查余额和分组':v.uploads?'已连接 · 支持本地素材':'已连接 · 在 Codex 对话中描述画面即可')
  $('video-toggle').setAttribute('aria-checked',String(!!v.enabled))
  $('video-toggle').disabled=!ready||!v.enabled&&(!v.available||!!s.shared?.pending)
  hide('video-reconnect',!v.enabled||!v.available||v.consent)
  $('video-reconnect').disabled=!ready||!!s.shared?.pending
  if(videoScope!==s.usage.scope){
    $('video-guide').open=!jobs.length
    $('video-options').open=false
    videoScope=s.usage.scope
  }
  label('video-materials',!freshUsage(s)||!v.available?'请刷新账户，查看当前可用的素材类型。':
    v.uploads&&v.runningHubUploads?'拖入图片指定首帧或首尾帧，也可用图片、视频和音频做全能参考。确认后，AI Whale 会把原文件传给 RunningHub。生成前另行确认费用。':
    v.uploads?'拖入图片指定首帧或首尾帧，也可拖入图片、视频和音频做全能参考。核对后确认上传，临时链接 30 分钟后过期。':
    v.references?'首帧、首尾帧或全能参考可使用公开 HTTPS 链接。'+(v.enabled?'当前未开放本地上传。':'开启后可查看本地上传权限。'):
    '当前仅支持文字描述。')
  label('video-models',v.models?.length?v.models.map(m=>m.label).join('、'):'当前暂无可用模型。')
  label('video-count',active?active+' 个进行中':jobs.length?'最近 '+jobs.length+' 条':'')
  hide('video-empty',!!jobs.length)
  const next=JSON.stringify([videoScope,jobs,ready,v.canPoll])
  if(videoListKey===next)return
  videoListKey=next
  const focus=box.contains(document.activeElement)?document.activeElement.dataset.target:''
  box.replaceChildren()
  for(const job of jobs){
    const card=child(box,'article','wl-video-card')
    const head=child(card,'div','wl-video-line')
    child(head,'b','',job.details)
    child(head,'span','',job.charge)
    const note=child(card,'div','wl-video-state',job.message)
    note.dataset.tone=job.saved?'ok':['topup','review','expired','not_found','failed'].includes(job.state)?'warn':'normal'
    const foot=child(card,'div','wl-video-line')
    const time=new Date(job.created*1000)
    const day=time.toLocaleString('zh-CN',{month:'numeric',day:'numeric',hour:'2-digit',minute:'2-digit',hour12:false})
    child(foot,'small','',day+' · '+job.number)
    function action(name,text){
      const btn=child(foot,'button','wl-text',text)
      btn.type='button'
      btn.disabled=!ready||!v.canPoll
      btn.dataset.target=job.id+'-'+name
      btn.onclick=()=>{
        if(next===videoListKey&&videoReady(state))post('video-'+name,job.id)
      }
      if(focus===btn.dataset.target)btn.focus({preventScroll:true})
    }
    action('copy','复制编号')
    if(job.saved)action('open','查看文件')
    else if(job.retry)action('refresh',['saved','download'].includes(job.state)?'重新下载':'查进度')
  }
}
function drawWallet(s){
  const a=s.mode==='relay'&&!needsLogin(s)?s.account:null
  hide('wallet',!a);hide('pricing',!a)
  hide('copy-device',!a||!!s.code||typeof s.usage?.scope!=='string'||!s.usage.scope)
  $('copy-device').disabled=!!s.busy||!freshUsage(s)
  // Clear private text and previous buttons even when the launch screen is hidden.
  if(!a){
    label('wallet-level','');label('wallet-model','')
    for(const id of ['user','email','money','spent','expires','usage-status']){
      label(id,'');$(id).removeAttribute('title')
    }
    $('tiers').replaceChildren()
    return
  }
  for(const [id,text] of [['user',a.name||'AI Whale'],['email',a.email||'']]){
    label(id,text);$(id).title=text
  }
  const status=usageState(s),current=freshUsage(s)
  const updated=localTime(s.usage?.updatedAt),expires=localTime(s.usage?.expiresAt,true)
  const caption=({ready:'已更新',loading:'刷新中',stale:'数据已过期',offline:'离线',error:'刷新失败'})[status]||'待刷新'
  const when=updated?(current?' ':' · 上次更新 ')+updated:''
  label('usage-status',caption+when)
  $('usage-status').dataset.state=status
  $('usage-status').title=[s.usage?.issue,updated?'上次更新 '+localTime(s.usage.updatedAt,true)+'（本地时间）':''].filter(Boolean).join(' · ')
  label('expires',expires?'授权至 '+expires:'授权到期时间暂不可用')
  $('expires').title=$('expires').textContent+'（本地时间）'
  label('balance-label',current?'账号共享余额':'上次共享余额')
  label('spent-label',current?'账号今日消费':'账号日消费')
  for(const [id,amount] of [['money',a.balance],['spent',current?a.today:null]]){
    label(id,money(amount))
    $(id).dataset.long=String($(id).textContent.length>10)
    $(id).title=(id==='spent'?'全账号消费，按网站统计日汇总':'同一账号的所有设备共用余额')+' · '+(Number.isFinite(amount)?amount+' 美元':'暂不可用')
  }
  $('refresh').disabled=$('logout').disabled=!!s.busy||status==='loading'
  $('recharge').disabled=!!s.busy||!current
  drawGroups(a)
}
function drawRelay(s){
  const status=usageState(s),login=needsLogin(s),pair=!!s.code
  const a=!login&&s.account
  hide('guide',!!a);hide('cancel-pair',!pair);hide('code',!pair);hide('forget',login)
  label('code',s.code)
  const title=({expired:'授权已过期',revoked:'授权已失效',loading:'正在刷新账户…',offline:'暂时离线',error:'账户刷新失败',stale:'账户数据已过期'})[status]
  label('guide-title',pair?'核对本机配对码':title||(login?'登录 AI Whale':'正在连接 AI Whale'))
  const info=pair?'请核对同一次登录的配对码并确认。5 分钟内有效。':s.usage?.issue||
    (login?'可使用系统浏览器或在此窗口登录 AI Whale。登录后请核对本机配对码。':status==='loading'?'正在核对本机授权、余额和分组。':'暂时无法读取账户数据，请检查连接后刷新。')
  hide('guide-title',$('guide-title').textContent===titles.login)
  label('guide-info',info);$('guide-info').title=info
  hide('browser',!login);hide('internal',!pair)
  label('browser',pair?'重新打开授权页 ↗':'使用浏览器登录 ↗')
  $('browser').disabled=s.busy&&!pair
  $('forget').disabled=!!s.busy||status==='loading'
  if(!a){
    $('primary').disabled=!!s.busy||status==='loading'
    return [pair?'等待登录确认…':login?'使用浏览器登录':status==='loading'?'正在刷新…':'刷新账户','每台电脑独立授权，可在网站随时撤销']
  }
  if(needsTier(s)){
    $('primary').disabled=!!s.busy
    return ['启动 Codex','请先选择价格分组']
  }
  const ready=canApply(s)
  $('primary').disabled=!!s.busy||!ready
  if(ready)return ['启动 Codex','启动后，同目录的原版 Codex 也通过 AI Whale 计费']
  if(freshUsage(s)&&!allowed(a).some(g=>g.id===a.group_id)){
    return [allowed(a).length?'请先选择本机分组':'暂无可用 GPT 分组','选择只在这台电脑生效，其他设备保持原分组']
  }
  return ['启动 Codex',usageHint(s)]
}
const marketCount=()=>innerHeight<620?2:4
function marketControls(){
  const enabled=!state.busy&&!marketPending&&!!state.version
  $('scan').disabled=$('market-rescan').disabled=!enabled
  const count=marketCount(),start=Math.floor(marketOffset/count)*count
  $('market-prev').disabled=!enabled||start===0
  $('market-next').disabled=!enabled||!markets||start+count>=markets.length
  for(const button of $('results').querySelectorAll('button'))button.disabled=!enabled
}
function requestMarket(action,value){
  if(marketPending||state.busy||!state.version)return
  marketPending=true
  if(action==='scan')drawMarkets(null)
  marketControls()
  post(action,value)
}
function turnMarket(delta){
  const count=marketCount()
  const offset=(Math.floor(marketOffset/count)+delta)*count
  if(!markets||marketPending||state.busy||offset<0||offset>=markets.length)return
  marketOffset=offset
  drawMarkets(markets)
}
bind('market-prev',()=>turnMarket(-1))
bind('market-next',()=>turnMarket(1))
function drawMarkets(list){
  if(markets!==list){
    marketOffset=0
    if($('dialog').dataset.market)dismissConfirmation()
  }
  markets=list
  const box=$('results');box.replaceChildren()
  for(const id of ['results','advice','market-nav','market-rescan'])hide(id,!list)
  label('scan',list?'收起':'开始检测')
  $('scan').setAttribute('aria-expanded',String(!!list))
  $('toolbox').dataset.results=String(!!list)
  if(!list){label('market-page','');label('advice','');return}
  // Retain the first visible item when a resize changes the page size.
  const count=marketCount(),pages=Math.ceil(list.length/count)
  const index=Math.floor(marketOffset/count)
  // Keep the navigation in place on a short final page.
  box.style.gridTemplateRows=pages>1?'repeat('+count+', minmax(36px, auto))':''
  hide('market-nav',pages<=1)
  label('market-page',pages>1?(index+1)+' / '+pages+' · 共 '+list.length+' 项':'')
  label('advice',list.length?'仅处理本机 Codex 插件目录。可用插件和权限以 Codex 为准。':'未发现可用来源，请检查 Codex 版本。')
  for(const entry of list.slice(index*count,(index+1)*count)){
    const row=child(box,'div','wl-check')
    row.setAttribute('role','listitem')
    child(row,'span','',entry.name).title=entry.name
    const status=child(row,'b','',entry.status)
    status.title=entry.status
    status.dataset.ok=String(!!entry.ok)
    if(!entry.repair)continue
    const verb=entry.curated?(entry.ok?'重建':entry.status==='未初始化'?'初始化':'修复'):'刷新'
    const button=child(row,'button','wl-small',verb)
    button.setAttribute('aria-label',verb+'「'+entry.name+'」')
    button.onclick=()=>{
      if(!button.isConnected||marketPending||state.busy||list!==markets)return
      $('dialog').dataset.market='true'
      if(entry.curated){
        confirmAction(verb+'官方插件目录？','将从 GitHub 下载约 34 MB 的 OpenAI 插件目录并校验，原目录会另存为备份。此操作不会安装插件。请先保存任务并退出 Codex。','确认'+verb,()=>requestMarket('repair-catalog'))
      }else{
        confirmAction('刷新「'+entry.name+'」？','将调用 Codex 的市场更新命令，从该来源下载最新清单。只继续操作你信任的来源。请先保存任务并退出 Codex。','确认刷新',()=>requestMarket('repair',entry.name))
      }
    }
  }
  marketControls()
}
function drawHistory(s,scope){
  const shared=s.shared||{}
  const report=shared.report, result=s.history
  const current=currentRoute(s)
  hide('view-home',!shared.hasHome)
  const switchWarning=switchIssue(s)
  const warning=!!(shared.pending||switchWarning||result?.warnings||report?.missing||report?.locked||report?.encrypted)
  const ready=canApply(s)
  label('history-label',shared.pending?'需要还原设置':switchWarning?'查看切换结果':warning?'查看本机记录':shared.firstUse?'本机记录说明':'共用本机记录')
  $('history-quick').dataset.state=warning?'warning':shared.firstUse?'new':'on'
  label('history-badge',shared.pending?'上次切换中断':'当前通道 · '+current)
  $('history-badge').dataset.tone=warning?'warn':shared.mode==='external'?'neutral':'ok'
  label('history-impact',s.mode==='relay'
    ?'切换后，直接打开 Codex 也会通过 AI Whale 续聊，相关上下文会发送给 AI Whale，并按本机分组计费。'
    :'切换后，直接打开 Codex 也会使用官方通道。续聊时，相关上下文会发送给官方服务。')
  const switchReady=ready||(s.mode==='direct'&&!missingChoice(s)&&shared.mode==='external'&&s.version)
  const status=shared.pending?'操作中断，请先还原设置':switchReady&&shared.mode==='external'?'切换时将备份并覆盖旧通道':
    ready?'已选「'+scope+'」 · 请先退出 Codex':s.mode==='relay'?usageHint(s):missingChoice(s)?'请返回启动页重新选择账号':'请先登录官方账号'
  label('history-now-summary',status)
  $('history-now-summary').title=status
  label('shared-restore-summary',shared.canRestore?'恢复官方通道，保留新增的对话':'暂无可还原的通道设置')
  $('shared-restore').disabled=!!s.busy||!shared.canRestore
  $('diagnose').disabled=!!s.busy
  $('export-open').disabled=!!s.busy
  $('preview-open').disabled=!!s.busy
  $('history-now').disabled=!!s.busy||!switchReady||!!shared.pending
  $('history-list').disabled=!!s.busy||!canReadHistory(s)
  $('history-import').disabled=!!s.busy||!ready||!!shared.pending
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
  if(s.mode==='direct'&&s.identity?.canResume===false&&ready&&!shared.pending)
    lines.unshift('当前版本无法确认工作区，可启动后手动打开对话。')
  label('history-info',lines.join(' · '))
  hide('history-info',!lines.length)
  $('history-info').dataset.alert=String(!!result?.warnings)
  if(!$('recent-dialog').hidden){
    // A background poll may briefly suspend access. Keep the search and
    // page intact until the host returns the same scope or invalidates it.
    const polling=s.mode==='relay'&&s.usage?.scope&&usageState(s)==='loading'&&s.connected&&!s.shared?.pending
    if(thread)for(const id of ['check','export','open'])$('thread-'+id).disabled=!threadReady()
    if(s.hasRecent===false||!polling&&!canReadHistory(s))closeRecent()
    else for(const btn of $('recent-list').querySelectorAll('button'))btn.disabled=!!s.busy||!!polling
  }
}
function drawLanguage(s,applying){
  const lang=s.language||{unavailable:true}
  const apply=$('language-apply'),option=$('language-option')
  const restore=lang.changed?'保留更改':lang.originalChinese?'关闭离线加载':'恢复原语言'
  const blocked=lang.unavailable?'无法读取语言设置':s.shared?.pending?'请先还原通道设置':
    !s.version||s.programChoiceRequired?'请先选择 Codex 程序':''
  let summary,action='offline',caption='启用简体中文',alternative='',extra=''
  let hint='也可以在 Codex 设置中选择 General → Language → 简体中文。'
  if(lang.pending){
    const queued=lang.pending==='restore'?restore:lang.pending==='offline'?'启用简体中文':'仅保存中文偏好'
    summary=lang.unsupported&&lang.pending==='offline'?'简体中文设置待处理':queued+' · 下次从启动器打开时应用'
    action='cancel';caption='取消更改'
  }else if(lang.changed){
    summary='已手动更改语言，保留后可重新选择'
    action='restore';caption=restore
  }else if(lang.unsupported){
    summary=lang.offline?'已保留离线设置':lang.chinese?'已选中文偏好':''
    if(lang.managed){action='restore';caption=restore}
    else{action='chinese';caption=lang.chinese?'已选简体中文':'仅保存中文偏好'}
  }else if(lang.offline){
    summary=lang.result==='unconfirmed'?'上次启动未能确认中文显示，请检查 Codex 界面':
      lang.result==='ready'?'简体中文 · 上次启动已应用离线设置':'已启用 · 下次从启动器打开时尝试加载中文'
    action='restore';caption=restore
  }else if(lang.chinese){
    summary='已选中文偏好 · 尚未启用离线加载'
    if(lang.managed){alternative='restore';extra='恢复原语言'}
  }else{
    summary='启用后，从 AI Whale 重启 Codex 时尝试离线加载中文'
    alternative='chinese';extra='仅保存中文偏好'
  }
  if(lang.unsupported){
    summary='当前版本不支持离线加载'+(summary?' · '+summary:'')
    hint='当前版本只能使用 Codex 自身的语言偏好，部分界面可能仍显示英文。'
  }
  if(lang.offline&&!lang.changed&&!lang.pending){
    hint=lang.originalChinese?'你原先已选简体中文，关闭离线加载后仍保留中文偏好。':
      '恢复原语言会同时关闭离线加载。也可以只关闭离线加载，保留中文偏好。'
    if(!lang.originalChinese){alternative='standard';extra='仅关闭离线加载，保留中文'}
  }
  $('language-guide').querySelector('p').hidden=!!lang.unsupported
  const detail=applying?s.toolProgress:blocked||summary
  label('language-summary',detail)
  $('language-summary').title=detail
  label('language-apply',caption)
  apply.value=action
  apply.disabled=!!(s.busy||blocked||applying||action==='chinese'&&lang.chinese)
  if(action==='offline')apply.setAttribute('aria-haspopup','dialog')
  else apply.removeAttribute('aria-haspopup')
  label('language-hint',hint)
  label('language-option',extra)
  option.value=alternative
  option.hidden=!alternative||!!blocked
  option.disabled=option.hidden||apply.disabled
}
function drawTools(s){
  const scope=historyScope(s)
  drawHistory(s,scope)
  const applying=s.toolProgress?.includes('语言')
  drawLanguage(s,applying)
  const detail=(!applying&&s.toolProgress)||'检查官方目录与 Git 来源'
  label('market-summary',detail)
  $('market-summary').title=detail
  $('toolbox').setAttribute('aria-busy',String(!!s.toolProgress))
  marketControls()
}
// The sheet never changes the selected provider or unmounts the home page.
// All status, charges and model names come from the native snapshot.
function drawHome(s){
  const relay=s.mode==='relay',a=relayAccount(s),image=imageOffer(s)
  const group=a&&allowed(a).find(g=>g.id===a.group_id)
  const selected=s.profiles.find(p=>p.id===selectedId(s))
  const info=selected?.summary||(!selected&&(!s.identity||s.identity.verified)?s.defaultSummary:null)
  const accountName=missingChoice(s)?'重新选择账号':selected?.title||'本机 Codex'
  const guide=needsTier(s)&&!s.busy
  $('details').classList.toggle('wl-needs-tier',guide)
  if(!guide)clearTierTip()
  const groupName=group?levelNames[group.id]+' · '+groupRate(group):guide?'选择价格分组':'选择分组'
  const summary=!relay?[accountName,info?.plan].filter(Boolean).join(' · '):
    !a?'登录与授权':!freshUsage(s)?'刷新账户':groupName
  const login=relay&&needsLogin(s)&&!s.code&&!s.shared?.pending
  $('primary').toggleAttribute('data-browser-login',login)
  hide('details',login)
  hide('window-login',!login)
  $('window-login').disabled=!!s.busy
  label('summary',summary)
  for(const badge of [$('option-icon'),$('wallet-icon')]){
    const icon=levelIcons[group?.id]
    if(icon)badge.dataset.tier=icon
    else delete badge.dataset.tier
    badge.replaceChildren(glyph(!relay?'user':icon||'cube'))
  }
  $('details').title=guide?'':relay&&a?'本机分组 · '+(group?.name||summary):relay?'登录与授权':'选择与管理账号'
  hide('quick-add',relay||$('add').hidden)
  $('quick-add').disabled=$('add').disabled
  for(const id of ['quick-image','quick-toggle','wallet-image'])hide(id,!image)
  $('quick-image').title=image?$('image').title:''
  $('quick-toggle').disabled=$('image-toggle').disabled||!image
  $('quick-toggle').setAttribute('aria-checked',$('image-toggle').getAttribute('aria-checked'))
  $('quick-toggle').title=image?$('image-toggle').title:''
  label('account-name',relay?a?.name||(needsLogin(s)?'未登录':'账户与授权'):info?.email||accountName)
  label('account-balance',a&&freshUsage(s)?money(a.balance):'')
  $('account').dataset.mode=s.mode
  $('account').title=relay?'余额与设备管理':'官方账号管理'
  $('account').querySelector('.wl-portrait').replaceChildren(...(relay?[]:[glyph('user')]))
  label('wallet-level',a?groupName:'')
  label('auth-state',freshUsage(s)?'已授权':'待刷新')
  const auto=imageDefault(image),on=image&&(image.enabled||auto)
  label('wallet-model',!image?'':!on?'关闭':image.model?imageNames.get(image.model)?.replace(/^GPT Image /,'')||'暂不可用':'自动')
  $('install-link').disabled=$('install').disabled
  $('login').disabled=$('primary').disabled
  label('login',needsLogin(s)?'在此窗口登录':'刷新账户')
  hide('login',!!s.code)
  const waiting=relay?s.code?'login':'':s.authTitle?'official':''
  if(waiting!==waitingFor){
    if(waiting)showSheet(waiting)
    else if(sheet.dataset.view===waitingFor)endSheet()
    waitingFor=waiting
  }
  if(sheet.open){
    const view=sheet.dataset.view
    if((view==='video'&&!videoOffer(s))||(view==='image'&&!image)||(view==='groups'||view==='wallet')&&!a||
      view==='official'&&relay||view==='login'&&(!relay||a))endSheet()
  }
  drawPreferences(s)
}
document.addEventListener('keydown',e=>{
  if(e.defaultPrevented||e.repeat||e.isComposing||e.ctrlKey||e.metaKey||e.altKey||e.shiftKey||
     !state||$('main').hidden||document.querySelector('dialog[open],.wl-intro'))return
  if(!updatePanel.hidden){
    if(e.key==='Escape'){e.preventDefault();stopUpdate()}
    return
  }
  if(e.key==='Escape'&&!$('tier-tip').hidden){
    clearTierTip()
    return
  }
  if(e.key==='Escape'&&$('launch').hidden){
    if(e.target===$('recent-search')&&e.target.value)return
    page('launch')
  }
  else if(e.key==='Enter'&&!$('launch').hidden&&e.target===document.body){
    e.preventDefault()
    $('primary').click()
  }
})
function draw(){
  const s=state,relay=s.mode==='relay'
  whaleLogo.sync(s,systemMotion.matches)
  document.documentElement.className=$('app').dataset.theme=s.dark?'dark':'light'
  document.documentElement.style.colorScheme=s.dark?'dark':'light'
  $('theme').setAttribute('aria-label',s.dark?'切换到浅色模式':'切换到深色模式')
  for(const id of ['direct','relay']){
    pressed($(id),id===s.mode)
    $(id).dataset.active=String(id===s.mode)
  }
  label('version',s.version?'Windows · '+programSource(s.channel)+' '+s.version:'Windows · 尚未安装')
  $('install').title='安装与更新 · '+$('version').textContent
  const current=activeProgram(s)
  hide('program',!s.version||!s.programName)
  label('program-name',s.programName||'')
  label('program-version',s.version?'v'+s.version:'')
  $('program').title=[s.programName,s.version,current?.hasPath?'查看程序位置和数据目录':'选择启动程序'].filter(Boolean).join(' · ')
  $('program').disabled=!!s.busy
  label('route','当前通道 · '+currentRoute(s))
  $('route').dataset.tone=s.shared?.pending?'warn':s.shared?.mode==='external'?'neutral':'ok'
  drawPackages()
  drawHistoryProgress(s)
  drawSwitchResult(s)
  drawUpdate(s)
  drawCodex(s)
  drawWallet(s)
  drawImage(s)
  drawVideo(s)
  if(!relay||!s.code)label('code','')
  if($('main').hidden){clearTierTip();endSheet();closeRecent();return}
  for(const id of ['direct','relay','primary','install','manage','add','official-login','limits','devices'])$(id).disabled=s.busy
  drawTools(s)
  hide('accounts',relay);hide('guide',!relay)
  drawProfiles()
  let action=s.authTitle?'等待浏览器授权…':s.verified?'启动 Codex':'登录并启动 Codex'
  let hint=s.verified?'启动后，同目录的原版 Codex 也使用官方通道':'浏览器授权后，同目录的原版 Codex 也使用官方通道'
  if(relay)[action,hint]=drawRelay(s)
  if(s.shared?.mode==='external'&&(!relay||canApply(s))){
    hint=relay?'启动时覆盖旧通道，同目录的原版 Codex 也通过 AI Whale 计费':'启动时备份旧配置，同目录的原版 Codex 也会切换至官方通道'
  }
  if(!relay&&missingChoice(s)){
    action='启动 Codex'
    hint='上次选择的账号不可用，请重新选择本机登录或其他账号'
    $('primary').disabled=true
  }
  if(s.shared?.pending){
    action='前往还原设置'
    hint='上次切换中断，请先还原设置'
    $('primary').disabled=!!s.busy
  }
  label('launch-label',action)
  const critical=s.shared?.pending||s.shared?.mode==='external'||missingChoice(s)&&!relay||
    relay&&s.account&&!needsLogin(s)&&!canApply(s)
  const guide=needsTier(s)
  label('message',critical&&!guide?hint:'')
  $('message').title=hint
  $('primary').title=guide?'':hint
  drawHome(s)
  if(updatedCodex&&!s.busy){
    const version=updatedCodex
    // ResumeAccount may still be refreshing the current AI Whale session.
    // Only offer a launch once we know we can use the normal launch path.
    const home=!$('launch').hidden&&!$('main').hidden&&!document.querySelector('dialog[open]')
    if(version===s.version&&home&&relay&&s.connected&&usageState(s)==='loading')return
    updatedCodex=''
    if(version!==s.version)return
    if(home&&!critical&&!guide&&!s.authTitle&&!s.programChoiceRequired&&!$('primary').disabled&&canApply(s)){
      label('stay','稍后启动')
      confirmAction('Codex 已更新','已确认版本 '+version+' 可用。现在用当前账号和设置启动新版吗？',
        '启动新版',()=>$('primary').click(),relay)
    }else tip('Codex 已更新至 '+version+'。请在首页确认账号后启动。')
  }
}
bind('primary',()=>{
  if(!updatePanel.hidden)return
  if(state.shared?.pending){page('history');return}
  const relay=state.mode==='relay'
  if(relay && (needsLogin(state)||!state.account)){post(needsLogin(state)?'login-browser':'refresh');return}
  if(needsTier(state)){
    if(!state.busy)guideTier()
    return
  }
  if(relay&&!canApply(state))return
  if(!state.version||state.programChoiceRequired){installer();return}
  post('launch',relay&&imageSelectable(state)&&imageDefault(state.image)?'image-auto':'')
})
bridge.addEventListener('message',e=>{
  const {type,data}=e.data
  if(type==='codex-updated'){updatedCodex=data;return}
  if(type==='codex-question'){
    if($('dialog').open)dismissConfirmation()
    hide('toast',true);hide('sheet-note',true)
    $('dialog').dataset.restart=data.id
    $('dialog').dataset.codex=''
    const target=data.channel==='msix'?'MSIX 版':'便携版'
    const change=data.change?'更新后将改用这个版本启动。':''
    const running=data.running?'请先保存工作，等待任务完成。确认后将请求 Codex 正常退出。若无法退出，更新会停止。':
      '更新期间请保持 Codex 关闭。完成后可从首页启动新版。'
    const action=data.existing?(data.running?'退出并切换':'使用新版'):(data.running?'退出并更新':'下载并更新')
    confirmAction(data.existing?'使用已安装的 Codex 新版吗？':'更新 Codex '+target+' 吗？',
      '当前版本　'+data.current+'\n更新版本　'+data.latest+'\n\n'+running+'\n\n'+change+'保留本机对话、项目和启动器设置。',
      action,()=>post('restart-now',data.id))
    return
  }
  if(type==='restart-question'){
    if($('dialog').open)dismissConfirmation()
    hide('toast',true);hide('sheet-note',true)
    $('dialog').dataset.restart=data.id
    label('stay','稍后手动重启')
    confirmAction('现在重启 Codex 吗？',data.reason+
      '\n\n请先保存工作，等待正在运行的任务完成。选择稍后重启时，请自行退出 Codex，再从启动器打开。',
      '立即重启',()=>post('restart-now',data.id))
    return
  }
  if(type==='state'){
    const changed=state?.mode==='relay'&&(state.usage?.scope!==data.usage?.scope||
      state.connected!==data.connected||state.account?.group_id!==data.account?.group_id)
    if(state && (state.mode!==data.mode || state.selected!==data.selected || state.channel!==data.channel || state.version!==data.version || changed)){
      drawMarkets(null);editing='';manage=false
      hide('language-guide',true)
      $('language-help').setAttribute('aria-expanded','false')
      dismissConfirmation()
      closeRecent()
    }
    // Failed scans and repairs end without a new markets message.
    if(marketPending&&!data.busy){
      marketPending=false
      drawMarkets(null)
      label('scan','重新检测')
    }
    if(markets&&activeProgram(state)?.key!==activeProgram(data)?.key)drawMarkets(null)
    if($('dialog').open&&$('dialog').dataset.requiresUsage==='true'&&!freshUsage(data))dismissConfirmation()
    if($('dialog').open&&imageConsent&&imageConsent!==imageDialogKey(data))dismissConfirmation()
    if($('dialog').open&&videoConsent&&videoConsent!==videoDialogKey(data))dismissConfirmation()
    if(languageConsent&&languageConsent!==languageDialogKey(data))dismissConfirmation()
    if(state && ((!state.version&&data.version) || (state.channel!==data.channel&&data.version))){
      showInstaller=false;page('launch')
    }
    if(state?.version&&!data.version){showInstaller=false;showDownloads=false;channel='msix';page('launch')}
    if(data.programChoiceRequired&&!state?.programChoiceRequired)showDownloads=false
    const action=state?.mode==='relay'&&data.mode==='relay'&&data.account&&freshUsage(data)&&
      data.choice?.source&&data.choice.source===state.usage?.scope?data.choice.action:''
    const savedImage=action.startsWith('image-')
    if(state&&sheet.open&&(state.mode!==data.mode||
       state.mode==='relay'&&state.usage?.scope!==data.usage?.scope)){
      // Enabling a model may rotate the device scope. Keep this panel open only
      // when the host confirmed this device's own change, discarding any draft.
      if(sheet.dataset.view==='image'&&savedImage){
        imageDraft=null;preparingModel=false
      }else if(sheet.dataset.view==='video'){
        if(!['video-enable','video-disable'].includes(action))endSheet()
      }else if(['image','groups','wallet','official'].includes(sheet.dataset.view))endSheet()
    }
    state=data;draw()
    if(action==='group')whaleLogo.respond('success')
    else if(savedImage)whaleLogo.respond(action==='image-disable'?'thinking':'image')
  }
  if(type==='switch-progress' && state?.busy && switchActive(state)){
    state.switching=data.switching
    state.historyProgress=data.historyProgress
    drawHistoryProgress(state)
  }
  if(type==='progress' && state){
    state.packageProgress=data
    showProgress(data)
  }
  if(type==='launcher-update'&&state?.busy&&!updatePanel.hidden){
    state.launcherUpdate=data
    drawLauncherUpdate(data)
  }
  if(type==='tip')tip(data)
  if(type==='diagnostic')diagReceive(data)
  if(type==='preview')previewReceive(data)
  if(type==='preview-only'){
    hide('installer',true)
    $('preview-open').click()
  }
  if(type==='diagnostic-only'){
    hide('installer',true)
    $('diagnose').click()
  }

  if(type==='installed'){
    showInstaller=false;showDownloads=false;channel=data==='portable'?'portable':'msix'
    for(const id of ['locate-dialog','registration-dialog'])if($(id).open)$(id).close()
    page('launch')
    if(state?.version)draw()
  }
  if(type==='install-error')openRegistration(data)
  if(type==='locate-error')openLocate(data)
  if(type==='history-list' && state?.version && !switchActive(state) && canReadHistory(state)){
    if($('history').hidden||$('main').hidden){post('history-dismiss');return}
    if(sheet.dataset.view==='thread')endSheet()
    recent=data;recentPage=0
    if($('history-running').open)$('history-running').close()
    label('recent-scope','选择后用「'+historyScope(state)+'」打开。继续发消息时会使用该服务商。'+(data.length>=2000?'仅列出最近 2,000 条。':''))
    hide('recent-dialog',false);hide('recent-close',false);hide('history-list',true)
    $('screen').scrollTop=0
    filterProjects()
    drawRecent()
    $('recent-search').focus()
  }
  if(type==='markets'){marketPending=false;drawMarkets(data)}
})
window.addEventListener('resize',()=>{
  if(!state||!state.version||$('main').hidden)return
  drawProfiles()
  if(markets)drawMarkets(markets)
  drawRecent()
})
post('ready')
})()
