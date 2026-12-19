// Run against the built HTML with a fake native bridge. Never paired to a real account.
const {chromium}=require('playwright-core')
const assert=require('node:assert/strict')
const path=require('node:path')
const {pathToFileURL}=require('node:url')
const out=process.argv[2]||'build'
const state={version:'26.1215.2850.0',msix:'26.1215.2850.0',channel:'msix',verified:true,mode:'direct',provider:'external',selected:'p1',latest:'',code:'',dark:false,
  portable:true,language:{chinese:false,managed:false},updateLabel:'测试版 · 暂无更新的正式版',
  defaultSummary:{email:'ad****in@example.com',plan:'Free'},
  profiles:[{id:'p1',title:'工作账号',summary:{email:'li****ne@example.com',workspace:'AI Studio',plan:'Pro'}},{id:'p2',title:'个人账号',summary:{email:'an****ey@example.com',plan:'Plus'}}]}
const account={name:'Lin',email:'l•••@example.com',balance:17.8,today:1.25,group_id:6,enabled:true,groups:[
  {id:3,name:'GPT Plus',subscription:false,rate:0.15},
  {id:6,name:'GPT Pro',subscription:false,rate:0.35},
  {id:25,name:'GPT Pro 200',subscription:false,rate:0.70},
  {id:14,name:'其他线路',subscription:false,rate:1}
]}
;(async()=>{
 const browser=await chromium.launch({channel:'chrome',headless:true})
 try{
 const page=await browser.newPage({viewport:{width:548,height:735},deviceScaleFactor:1,reducedMotion:'reduce'})
 const errors=[]
 page.on('pageerror',e=>errors.push(e.message))
 page.on('console',m=>{if(m.type()==='error')errors.push(m.text())})
 await page.addInitScript(()=>{
    const events=new EventTarget()
    window.calls=[]
    window.chrome=window.chrome||{}
    window.chrome.webview={postMessage(m){window.calls.push(m)}, addEventListener:(name,cb)=>events.addEventListener(name,cb)}
    window.receive=(type,data)=>events.dispatchEvent(new MessageEvent('message',{data:{type,data}}))
 })
 await page.goto(pathToFileURL(path.resolve('build/index.html')).href)
 assert.deepEqual(errors,[])
 const click=id=>page.click('#wl-'+id,{timeout:2000})
 const send=async(data={},type='state')=>page.evaluate(([data,type])=>window.receive(type,data),[data,type])
 const last=async()=>page.evaluate(()=>window.calls.at(-1))
 const shot=async name=>{
    assert(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth))
    await page.screenshot({path:path.join(out,name+'.png'),fullPage:true})
 }
 assert.equal((await last()).action,'ready')
 await send(state)
 const selected=page.locator('.wl-profile[aria-pressed=true]')
 assert.equal(await selected.locator('.wl-plan').textContent(),'Pro')
 assert.equal(await selected.getAttribute('title'),'工作账号 · li****ne@example.com · AI Studio')
 await page.locator('.wl-profile').first().click();assert.deepEqual(await last(),{action:'select',value:''})
 await page.locator('.wl-profile').last().click();assert.deepEqual(await last(),{action:'select',value:'p2'})
 await send({...state,selected:'p2'});assert.equal(await selected.locator('.wl-plan').textContent(),'Plus')
 await send(state)
 await shot('official')
 await click('primary');assert.equal((await last()).action,'launch')
 await click('add');assert.equal((await last()).action,'add')
 await send({...state,authTitle:'账号 3',busy:true});await shot('official-wait')
 await click('cancel-official');assert.equal((await last()).action,'cancel')
 await send(state);await click('install');await shot('installer')
 await click('pkg-portable');await click('start-install')
 assert.deepEqual(await last(),{action:'install',value:'portable'})
 await send({...state,unpacked:'26.1215.2850.0'})
 await click('use-package');assert.equal((await last()).value,'portable')
 await click('close-installer')
 await click('relay');assert.equal((await last()).value,'relay')
 await send({...state,mode:'relay',account:null,connected:false})
 await shot('signin')
 await click('browser');assert.equal((await last()).action,'login-browser')
 await click('primary');assert.equal((await last()).action,'login')
 await send({...state,mode:'relay',code:'ABCD-1234',busy:true})
 await shot('pair')
 await click('browser');assert.equal((await last()).action,'pair-browser')
 await click('internal');assert.equal((await last()).action,'pair-inside')
 await click('cancel-pair');assert.equal((await last()).action,'cancel')
 const relay={...state,mode:'relay',account,connected:true,provider:'external'}
 await send({...relay,account:{...account,group_id:0,enabled:false}})
 assert(await page.isDisabled('#wl-primary'))
 assert.equal(await page.locator('.wl-tier').count(),3)
 await shot('first-group')
 await send(relay);assert.equal(await page.textContent('#wl-money'),'$17.80')
 await shot('relay')
 await send({...relay,dark:true});await shot('dark')
 await page.locator('.wl-tier').last().click();assert.equal(await page.locator('dialog').isVisible(),true)
 assert.notEqual((await last()).action,'group')
 await click('accept');assert.deepEqual(await last(),{action:'group',value:'25'})
 await click('primary');assert.equal((await last()).action,'launch')
 await click('recharge');await click('accept');assert.equal((await last()).action,'recharge')
 await click('open-tools')
 await shot('tools-home')
 await click('source-code');assert.equal((await last()).action,'source')
 assert.match(await page.textContent('#wl-language-summary'),/AI Whale/)
 await click('language-apply');assert.deepEqual(await last(),{action:'language',value:'chinese'})
 await send({...relay,language:{chinese:true,managed:true}})
 assert.equal(await page.textContent('#wl-language-apply'),'恢复原语言')
 await click('language-apply');assert.deepEqual(await last(),{action:'language',value:'restore'})
 await send({...relay,language:{changed:true,managed:true}})
 assert.equal(await page.textContent('#wl-language-apply'),'保留更改')
 await send({...relay,language:{chinese:true,managed:false}})
 assert(await page.isDisabled('#wl-language-apply'))
 await send(relay)
 await click('scan');assert.equal((await last()).action,'scan')
 const markets=[{name:'Codex 官方市场',curated:true,repair:true,status:'未初始化'},{name:'example',repair:true,status:'找到清单',ok:true}]
 await send(markets,'markets')
 await shot('tools')
 const marketButtons=page.locator('.wl-check button')
 await marketButtons.first().click();assert.equal((await last()).action,'scan')
 await click('stay');assert.equal((await last()).action,'scan')
 await marketButtons.first().click();await click('accept');assert.equal((await last()).action,'repair-catalog')
 await send({...relay,busy:true,toolProgress:'正在下载官方插件目录…'})
 assert(await marketButtons.last().isDisabled())
 assert.equal(await page.textContent('#wl-market-summary'),'正在下载官方插件目录…')
 await send([{...markets[0],ok:true,status:'已识别'},markets[1]],'markets')
 await send(relay)
 assert.equal(await marketButtons.first().textContent(),'重建')
 await marketButtons.last().click();await click('accept');assert.deepEqual(await last(),{action:'repair',value:'example'})
 await send(state);assert(await page.isHidden('#wl-results'))
 assert.match(await page.textContent('#wl-language-summary'),/工作账号/)
 await click('open-launch');await send({...relay,latest:'v0.1.3'})
 assert(await page.locator('#wl-banner').isVisible())
 await click('upgrade');await click('accept');assert.equal((await last()).action,'download')
 await page.setViewportSize({width:396,height:545})
 await send({...relay,account:{...account,groups:[...account.groups,...account.groups.map(g=>({...g,id:g.id+150,name:'测试超长的线路名称与特殊字符<img src=x>'}))]}})
 await shot('narrow')
 assert.equal(await page.locator('.group-name img').count(),0)
 const fresh={...state,version:null,msix:null}
 await send({...fresh,probing:true})
 assert(await page.isHidden('#wl-main'))
 assert(await page.isHidden('#wl-install-options'))
 await send(fresh)
 assert(await page.isHidden('#wl-main'))
 assert(await page.isHidden('#wl-close-installer'))
 assert(await page.isVisible('#wl-install-options'))
 await shot('fresh-small')
 await page.setViewportSize({width:552,height:736})
 await shot('fresh')
 await click('pkg-msix');await click('start-install')
 assert.deepEqual(await last(),{action:'install',value:'msix'})
 await send({...fresh,busy:true,packageProgress:{phase:'prepare',detail:'准备下载'}})
 await send({phase:'download',detail:'304 MB / 745 MB',percent:41,cancellable:true},'progress')
 assert.equal(await page.getAttribute('#wl-meter','value'),'41')
 await shot('progress')
 await click('stop-download');assert.equal((await last()).action,'cancel')
 await send(fresh)
 await click('pkg-portable');await click('local');assert.equal((await last()).value,'local-portable')
 await click('detect');assert.equal((await last()).action,'detect')
 await send({...fresh,busy:true,packageProgress:{phase:'verify',detail:'正在验证安装包'}})
 assert.equal(await page.getAttribute('#wl-meter','value'),null)
 await send({...state,busy:true,packageProgress:{phase:'check',detail:'正在确认桌面端和命令行程序可用'}})
 assert(await page.isHidden('#wl-main'))
 assert(await page.isHidden('#wl-stop-download'))
 await send(state)
 assert(await page.isVisible('#wl-main'))
 assert(await page.isHidden('#wl-installer'))
 await page.locator('.wl-profile').last().click();assert.equal((await last()).value,'p2')
 await click('manage');await page.getByRole('button',{name:'备注',exact:true}).last().click();await page.fill('#wl-name','本机');await page.press('#wl-name','Enter');assert.equal((await last()).action,'rename')
 await click('manage')
 const dimensions=[[352,412],[352,440],[374,486],[396,545],[375,560],[480,600],[490,588],[491,588],[552,625],[552,640],[552,716],[552,736],[552,788],[705,528],[748,412],[748,450],[760,524],[840,486],[848,564],[920,620],[1024,700],[1440,900]]
 const problems=[]
 for(const [width,height] of dimensions){
   await page.setViewportSize({width,height})
   const failed=await page.evaluate(({state,relay,fresh})=>{
     const $=id=>document.getElementById('wl-'+id)
     const show=data=>window.receive('state',data)
     const issues=[]
     const check=(id,required=[])=>{
       const doc=document.documentElement
       if(doc.scrollHeight>innerHeight+1||doc.scrollWidth>innerWidth+1)
          issues.push([id,doc.scrollWidth-innerWidth,doc.scrollHeight-innerHeight])
       for(const item of required){
         const el=$(item),r=el.getBoundingClientRect()
         if(r.width<=0 || r.height<=0 || r.left<0 || r.right>innerWidth+1 || r.bottom>innerHeight+1)issues.push([id,item])
       }
       for(const el of document.querySelectorAll('#wl-money,#wl-spent,#wl-recharge,.wl-tier,.wl-mode,.wl-package,.wl-accounts,.wl-wallet,.wl-profile,.wl-tool')){
         if(el.offsetWidth && el.scrollWidth>el.clientWidth+1)issues.push([id,el.id||el.className,'inner',el.scrollWidth-el.clientWidth])
       }
     }
     show(fresh);check('install',['pkg-msix','pkg-portable','start-install','local','store','detect'])
     show({...fresh,packageProgress:{phase:'download',detail:'345 MB / 745 MB',percent:46,cancellable:true}})
     check('progress',['stop-download','meter'])
     show(state);check('official',['primary','add','official-login'])
     const many={...state,profiles:Array.from({length:17},(_,i)=>({id:'p'+i,title:'工作项目的多账号备注测试'.repeat(2)})),selected:'p5',latest:'v0.1.3'}
     show(many);check('many',['primary','account-next','account-prev','manage','upgrade'])
     $('manage').click();check('manage',['account-nav','official-login']);$('manage').click()
     show({...state,authTitle:'账号 2',busy:true});check('authorizing',['cancel-official'])
     show({...state,mode:'relay'});check('signin',['primary','browser'])
     show({...state,mode:'relay',busy:true,code:'ABCD-1234'});check('pairing',['browser','internal','cancel-pair'])
     show(relay);check('relay',['primary','devices','recharge','refresh','tiers'])
     show({...relay,provider:'relay',account:{...relay.account,name:'很长的测试账号名'.repeat(8),email:'test'.repeat(20)+'@example.com',balance:123456.78,today:1234.56}})
     check('large',['devices','recharge','money','spent'])
     $('open-tools').click();check('tools',['language-help','language-apply','scan','check','restore','source-code'])
     show({...state,language:{managed:true,chinese:true}});check('restore-language',['language-apply'])
     $('language-help').click();check('language',['language-help']);$('language-help').click()
     window.receive('markets',Array.from({length:18},(_,i)=>({name:'example'.repeat(10)+i,status:'已找到清单',repair:true})))
     check('market',['market-nav','scan','market-next'])
     $('scan').click();$('open-launch').click()
     return issues
   },{state,relay,fresh})
   if(failed.length)problems.push([width,height,failed])
   if((width===352&&height===412)||(width===848&&height===564)){
     await send(relay);await shot(width===352?'minimum':'wide')
     await send(state);await shot(width===352?'minimum-direct':'wide-direct')
     await click('open-tools');await shot(width===352?'minimum-tools':'wide-tools');await click('open-launch')
   }
 }
 if(problems.length)console.error(JSON.stringify(problems))
 assert.equal(problems.length,0)
 console.log('Responsive layout passed at '+dimensions.length+' window sizes')
 assert.deepEqual(errors,[])
 console.log('UI passed: navigation, pairing, consent, balance, groups, theme, update, tools, accounts, escaping, responsive widths')
 }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1})
