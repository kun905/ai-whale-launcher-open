/* AI Whale / G04. time in milliseconds, progress from 0 to 1 */
const WhaleMotion = (() => {
  const states = {
    intro:['终端变身',1520,'外壳逐格散开，鲸鱼从后方浮出，运行符号变成双眼。'],
    idle:['待机',4800,'轻轻浮动，偶尔眨眼，尾巴随身体摆动。'],
    loading:['加载',1200,'波峰从左向右传递，适合等待接口响应。'],
    launch:['启动',1050,'收鳍蓄力，向上跃起，落回原位。'],
    thinking:['思考',2800,'视线左右移动，双鳍缓慢交替。'],
    download:['下载',1400,'蓝青色马赛克从左向右逐块生长。'],
    image:['生成图片',2000,'双眼亮起蓝青色方块，两颗像素星依次闪现。'],
    success:['完成',960,'轻跳一次，眯眼，右上角逐格拼出对勾。'],
    error:['出错',720,'短暂摇头，右侧出现提示，等待用户处理。'],
    sleep:['休眠',5400,'合眼慢呼吸，适合长时间无操作。']
  }
  const once = new Set(['intro','launch','success','error'])
  const original = "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"1000\" height=\"1000\" viewBox=\"0 0 1000 1000\"><g transform=\"translate(0 500) scale(1 0.9862244501328109) translate(0 -518)\"><g transform=\"translate(299 240) rotate(-10)\"><path fill=\"#101114\" d=\"M-9 70 Q-7 130 51 163 L77 145 Q21 127 11 70Z\"/><rect fill=\"#101114\" x=\"-65.5\" y=\"4\" width=\"37\" height=\"68\" rx=\"18.5\" transform=\"rotate(0 -47 38)\"/><rect fill=\"#101114\" x=\"-18.5\" y=\"23\" width=\"37\" height=\"78\" rx=\"18.5\" transform=\"rotate(0 0 62)\"/><rect fill=\"#101114\" x=\"28.5\" y=\"4\" width=\"37\" height=\"68\" rx=\"18.5\" transform=\"rotate(0 47 38)\"/></g><rect fill=\"#101114\" x=\"221.8847050625473\" y=\"428\" width=\"93.57421704401541\" height=\"272\" rx=\"46.787108522007706\" transform=\"rotate(0 268.671813584555 564)\"/><rect fill=\"#101114\" x=\"337.5487982702698\" y=\"351.144938157337\" width=\"93.57421704401541\" height=\"428.54875193375716\" rx=\"46.787108522007706\" transform=\"rotate(0 384.3359067922775 565.4193141242156)\"/><rect fill=\"white\" x=\"354.17845048339746\" y=\"555.2010051720939\" width=\"60.31491261776017\" height=\"129.27129863070934\" rx=\"30.157456308880086\" ry=\"30.578694641791632\"/><rect fill=\"#101114\" x=\"453.2128914779923\" y=\"310\" width=\"93.57421704401541\" height=\"490\" rx=\"46.787108522007706\" transform=\"rotate(0 500 555)\"/><rect fill=\"#101114\" x=\"568.8769846857148\" y=\"351.144938157337\" width=\"93.57421704401541\" height=\"428.54875193375716\" rx=\"46.787108522007706\" transform=\"rotate(0 615.6640932077224 565.4193141242156)\"/><rect fill=\"white\" x=\"585.5066368988422\" y=\"555.2010051720939\" width=\"60.31491261776017\" height=\"129.27129863070934\" rx=\"30.157456308880086\" ry=\"30.578694641791632\"/><rect fill=\"#101114\" x=\"684.5410778934373\" y=\"428\" width=\"93.57421704401541\" height=\"272\" rx=\"46.787108522007706\" transform=\"rotate(0 731.328186415445 564)\"/><g transform=\"translate(221.8847050625473 0) scale(1 1) translate(-221.8847050625473 0)\"><rect fill=\"#969EAB\" x=\"60\" y=\"579\" width=\"98\" height=\"158\" rx=\"49\" transform=\"rotate(-20 109 658)\"/></g><g transform=\"translate(1000 0) scale(-1 1)\"><g transform=\"translate(221.8847050625473 0) scale(1 1) translate(-221.8847050625473 0)\"><rect fill=\"#969EAB\" x=\"60\" y=\"579\" width=\"98\" height=\"158\" rx=\"49\" transform=\"rotate(-20 109 658)\"/></g></g></g></svg>"
  const tau = Math.PI*2
  const clamp = x => Math.max(0,Math.min(1,x))
  const pulse = (t,a,b) => Math.sin(Math.PI*clamp((t-a)/(b-a)))**2
  const around = (x,y,r,s=1,h=s) => 'translate('+x+' '+y+') rotate('+r+') scale('+s+' '+h+') translate('+(-x)+' '+(-y)+')'
  // The same outline and strokes are used in the desktop icon and the first frame.
  const shell='M310 321H690A136 136 0 0 1 826 457V673A136 136 0 0 1 690 809H310A136 136 0 0 1 174 673V457A136 136 0 0 1 310 321Z'
  const promptStrokes=[[345,461,456,565,345,669],[535,669,667,669]]
  const strokeWidth=64
  // The same 8 by 6 tile map as desktop.svg. Each clipped square moves
  // independently, so even the rounded corners break away without a jump.
  let mosaicId=0
  const ocean=['#101114','#121c30','#142b4d','#143f79','#18529e','#166ac1','#008bcc','#05b4d5','#12d2d7','#54f5de']
  const frost=['#f4f6ff','#e6efff','#d4e6ff','#c0dbff','#9ac8ff','#87bdfe','#68c6ff','#55d6f4','#44e4e2','#63f4e9']
  const rows=['00000001','00000102','00001024','00012346','00102457','01234589']
  function element(parent,name,attrs={}){
    const node=document.createElementNS(parent.namespaceURI,name)
    for(const [key,value] of Object.entries(attrs))node.setAttribute(key,value)
    parent.append(node)
    return node
  }
  function mosaicShell(root,light){
    const id='shell'+(++mosaicId), palette=light?frost:ocean
    const layer=element(root,'g',{'data-shell':''})
    element(element(element(layer,'defs'),'clipPath',{id}),'path',{d:shell})
    // Cover subpixel seams until the first tiles separate.
    const backing=element(layer,'path',{d:shell,fill:palette[0]})
    const tiles=[]
    rows.forEach((row,j)=>[...row].forEach((level,i)=>{
      const x=172+82*i,y=319+82*j,cx=x+41,cy=y+41
      const tile=element(layer,'g',{'clip-path':'url(#'+id+')'})
      const square=element(tile,'rect',{x,y,width:83,height:83,fill:palette[level]})
      const noise=((i*17+j*31+i*j*5)%23)/23
      const radius=Math.hypot(cx-500,cy-565)
      const delay=.13+.29*(1-radius/360)+.095*noise
      const dx=(cx-500)*.48+(noise-.5)*68,dy=(cy-565)*.54-42
      const tint=ocean[light?5+(i+j)%3:4+(i+2*j)%5]
      const channels=[1,3,5].map(k=>[parseInt(palette[level].slice(k,k+2),16),parseInt(tint.slice(k,k+2),16)])
      tiles.push(t=>{
        const p=clamp((t-delay)/.31)
        const travel=p*p, size=1-ease(p)
        tile.setAttribute('transform','translate('+dx*travel+' '+dy*travel+') '+around(cx,cy,0,size))
        tile.setAttribute('opacity',1-ease((p-.66)/.34))
        const mix=ease((p-.2)/.34)
        square.setAttribute('fill','rgb('+channels.map(([a,b])=>Math.round(a+(b-a)*mix)).join(',')+')')
      })
    }))
    return t=>{
      if(t>=1)layer.remove()
      else {
        backing.setAttribute('opacity',1-ease((t-.13)/.09))
        tiles.forEach(draw=>draw(t))
      }
    }
  }
  // Keep independent SVG paint servers for each mounted whale.
  function accents(svg,light){
    const id='ocean'+(++mosaicId),defs=element(svg,'defs')
    const pattern=(suffix,step,grid)=>{
      const name=id+suffix
      const node=element(defs,'pattern',{id:name,patternUnits:'userSpaceOnUse',width:step*grid[0].length,height:step*grid.length})
      grid.forEach((row,j)=>[...row].forEach((n,i)=>{
        element(node,'rect',{x:i*step,y:j*step,width:step+1,height:step+1,fill:ocean[n]})
      }))
      return 'url(#'+name+')'
    }
    const eyes=pattern('Eyes',30,light?['45','56','65','34']:['78','69','87','98'])
    const stars=element(svg,'g')
    for(const [x,y,step] of [[749,198,32],[866,287,21]]){
      const star=element(stars,'g')
      ;['00700','00600','56975','00800','00600'].forEach((row,j)=>[...row].forEach((n,i)=>{
        if(n!=='0')element(star,'rect',{x:x+(i-2.5)*step,y:y+(j-2.5)*step,width:step+1,height:step+1,fill:ocean[n]})
      }))
    }
    const check=element(svg,'g')
    ;[2,3,4,3,2,1,0].forEach((j,i)=>{
      element(check,'rect',{x:670+i*28,y:139+j*28,width:43,height:43,fill:ocean[[5,6,7,6,5,7,8][i]]})
    })
    return {eyes,stars,check}
  }
  function ease(t){t=clamp(t);return t*t*(3-2*t)}
  function terminal(root,paper,bars,eyes){
    const shellFrame=mosaicShell(root,paper!=='white')
    const strokes=eyes.map(eye=>{
      const el=element(root,'path',{fill:'none'})
      el.setAttribute('stroke',paper)
      el.setAttribute('stroke-linecap','round')
      el.setAttribute('stroke-linejoin','round')
      const width=+eye.getAttribute('width'), x=+eye.getAttribute('x')+width/2
      const top=+eye.getAttribute('y')+width/2, bottom=+eye.getAttribute('y')+ +eye.getAttribute('height')-width/2
      return {el,width,x,top,bottom}
    })
    return t=>{
      if(t>=1){
        shellFrame(1)
        strokes.forEach(({el})=>el.remove())
        for(const el of [...bars,...eyes])el.removeAttribute('opacity')
        return
      }
      shellFrame(t)
      // Grow behind the tiles, then settle just as the symbols become eyes.
      const rise=ease((t-.22)/.52)
      const lift=36*(1-rise)-18*pulse(t,.45,.88)
      const scale=.73+.27*rise+.035*pulse(t,.49,.87)
      for(const bar of bars){
        bar.setAttribute('transform','translate(0 '+lift+') '+around(500,555,0,scale))
        bar.setAttribute('opacity',ease((t-.12)/.07))
      }
      strokes.forEach(({el,width,x,top,bottom},i)=>{
        const p=ease((t-.18-i*.025)/.46)
        const mid=(top+bottom)/2+lift+(scale-1)*((top+bottom)/2-555)
        const open=ease((t-.60)/.23)+.09*pulse(t,.77,.93)
        const dy=(bottom-top)*(.04+.96*open)/2
        const center=500+(x-500)*scale
        const target=i?[center,mid+dy,center,mid-dy]:[center,mid-dy,center,mid,center,mid+dy]
        const points=promptStrokes[i].map((v,j)=>v+(target[j]-v)*p)
        el.setAttribute('d','M'+points.join(' '))
        el.setAttribute('stroke-width',strokeWidth+(width-strokeWidth)*p)
        // Blink at the handoff to the original eye shapes.
        const squeeze=1-.84*pulse(t,.52,.77)
        el.setAttribute('transform',around(x,mid,0,1,squeeze))
        eyes[i].setAttribute('opacity',0)
      })
    }
  }
  // Pointer gestures use the existing frame loop. A second tap can follow the
  // current motion, but a burst never leaves a long queue of delayed actions.
  function reactions(host){
    const gestures=[['wink',1120],['bounce',1050],['spout',1390]]
    let current=null,pending=null,index=0
    function stop(){
      current=pending=null
      delete host.dataset.reaction
    }
    function begin(next,now){
      current=next
      current.start=now
      host.dataset.reaction=next.name
    }
    function tap(event,official){
      if(pending)return
      const box=host.getBoundingClientRect()
      const side=event.detail&&event.clientX<box.left+box.width/2?-1:1
      const [name,duration]=official?['nod',680]:gestures[index++%gestures.length]
      const next={name,duration,side}
      if(current)pending=next
      else begin(next,performance.now())
    }
    function read(now,morphing){
      if(!current)return null
      // Hold a tap made during the account transition until the shape settles.
      if(morphing){current.start=now;return null}
      if(now-current.start>=current.duration){
        if(!pending||now-current.start>current.duration+250){stop();return null}
        begin(pending,now)
        pending=null
      }
      current.t=clamp((now-current.start)/current.duration)
      return current
    }
    return {tap,read,stop}
  }
  // A small pixel fountain, behind the body. The lobes share a downward
  // acceleration. Earlier drops start faster and travel farther.
  function fountain(root){
    const spray=element(root,'g',{'data-spout':'','pointer-events':'none'})
    root.prepend(spray)
    const column=[0,1,2,3].map(i=>element(spray,'rect',{
      x:484+(i%2?4:-4),width:32,height:32,fill:ocean[5+i]
    }))
    const drops=[]
    for(const side of [-1,1]){
      for(const [dx,peak,delay,size,color] of [[225,247,0,36,6],[127,300,.045,29,7],
          [277,163,.072,23,5],[79,239,.118,35,8],[167,161,.16,27,6],[33,173,.217,26,7]]){
        const rect=element(spray,'rect',{width:size,height:size,fill:ocean[color]})
        const h=peak+(side<0?-12:0)
        drops.push({rect,size,dx:side*dx,h,start:.145+delay+(side<0?.022:0),duration:Math.sqrt(h/550)})
      }
    }
    return t=>{
      spray.style.display=t==null?'none':''
      if(t==null)return
      column.forEach((pixel,i)=>{
        const rise=ease((t-.17-i*.038)/.135)
        pixel.setAttribute('y',326-(60+39*i)*rise)
        pixel.setAttribute('opacity',rise*(1-ease((t-.48-i*.04)/.135)))
      })
      for(const {rect,size,dx,h,start,duration} of drops){
        const u=clamp((t-start)/duration)
        rect.setAttribute('opacity',ease(u/.12)*(1-ease((u-.64)/.36)))
        rect.setAttribute('x',500+dx*u-size/2)
        rect.setAttribute('y',326-4*h*u*(1-u)-size/2)
      }
    }
  }
  // The five stripes are only masks. Every square has its own arrival time.
  // Put each layer directly above its stripe and below the eyes.
  function downloadTiles(svg,bars){
    const defs=element(svg,'defs'),cells=[],layers=[]
    const palette=['#1553b7','#1868d7','#187ded','#1096ee','#09a9e7','#09bedc','#0cd1d4','#50e6e1']
    bars.forEach((bar,b)=>{
      const id='fill'+(++mosaicId)
      const clip=element(defs,'clipPath',{id})
      const shape=bar.cloneNode(false)
      shape.removeAttribute('transform')
      shape.removeAttribute('style')
      shape.removeAttribute('fill')
      clip.append(shape)
      const layer=element(bar.parentNode,'g',{'clip-path':'url(#'+id+')','data-mosaic':b})
      bar.after(layer)
      layers.push(layer)
      const x=+bar.getAttribute('x'),y=+bar.getAttribute('y'),h=+bar.getAttribute('height')
      const step=+bar.getAttribute('width')/3,count=Math.ceil(h/step)
      for(let col=0;col<3;col++)for(let row=0;row<count;row++){
        const i=3*b+col,j=row-Math.floor(count/2)
        const seed=((i*19+row*13+i*row*7)%29)/29
        // A wavy leading edge, with the middle of each stripe advancing first.
        const rank=i+Math.abs(j+Math.sin(i*.68)*1.6)*.32+seed*1.15
        const tone=Math.max(0,Math.min(7,Math.round(.7+i*.31+j*.13+3.6*(seed-.5))))
        const cx=x+step*(col+.5),cy=y+h/2+step*(row+.5-count/2)
        const node=element(layer,'rect',{x:cx-step/2-.4,y:cy-step/2-.4,
          width:step+.8,height:step+.8,fill:palette[tone],visibility:'hidden'})
        cells.push({node,rank,cx,cy,color:palette[tone],size:0})
      }
    })
    cells.sort((a,b)=>a.rank-b.rank)
    let target=0,settled=0,until=0
    function paint(cell,k){
      if(cell.size===k)return
      const {node,cx,cy,color}=cell
      cell.size=k
      node.setAttribute('visibility',k?'visible':'hidden')
      if(k===1||k===0){
        node.removeAttribute('transform')
        node.setAttribute('fill',color)
      }else{
        node.setAttribute('transform',around(cx,cy,0,k))
        node.setAttribute('fill',k<.8?'#68f7ef':color)
      }
    }
    return (progress,ms,still)=>{
      if(progress===null){
        for(const layer of layers)layer.style.display='none'
        for(let i=0;i<target;i++)paint(cells[i],0)
        target=settled=until=0
        return
      }
      const count=Math.floor(clamp(progress)*cells.length)
      if(!target)for(const layer of layers)layer.style.display=''
      if(count<target){
        for(let i=count;i<target;i++)paint(cells[i],0)
        settled=Math.min(settled,count)
        until=ms
      }
      if(count>target){
        // Network reports can jump straight from 0 to 100. Bound the cascade
        // so even a burst catches up during the final restart transition.
        const start=Math.max(ms,until),end=Math.min(ms+255,start+(count-target-1)*13)
        for(let i=target;i<count;i++){
          cells[i].at=start+(end-start)*(i-target)/Math.max(1,count-target-1)
        }
        until=end
      }
      target=count
      for(let i=settled;i<target;i++){
        const cell=cells[i],k=still?1:ease((ms-cell.at)/128)
        if(!k)break
        paint(cell,k)
        if(k===1)settled=i+1
      }
    }
  }
  function mount(host){
    host.innerHTML=original
    const svg=host.firstElementChild, root=svg.firstElementChild
    svg.setAttribute('width','100%');svg.setAttribute('height','100%')
    const [tail,b0,b1,e1,b2,b3,e2,b4,left,right]=root.children
    const base=tail.getAttribute('transform')
    const bars=[b0,b1,b2,b3,b4], eyes=[e1,e2]
    const cy=+e1.getAttribute('y')+e1.getAttribute('height')/2
    const mirror=right.getAttribute('transform')
    const light=host.dataset.theme==='dark'
    const ink=light?'#f4f6ff':'#101114', paper=light?'#151a22':'white'
    for(const el of tail.children)el.setAttribute('fill',ink)
    svg.insertAdjacentHTML('beforeend','<g fill="#ed7049"><rect x="759" y="138" width="42" height="122" rx="21"/><circle cx="780" cy="308" r="23"/></g>')
    const warn=svg.lastElementChild
    const paint=accents(svg,light),{stars,check}=paint
    let morph,spray,tiles,downloading=false
    return function frame(state='idle',ms=0,progress=0,reduced=false,gesture=null){
      const duration=states[state][1]
      const t=reduced?1:once.has(state)?clamp(ms/duration):(ms%duration)/duration
      const s=Math.sin(t*tau), a=Math.sin(Math.PI*t)**2
      let y=0,x=0,tilt=0,flap=0,wag=0,blink=1,look=0,stretch=1
      switch(state){
        case 'idle':y=-23*s;wag=9*s;flap=7*s;blink=1-.93*pulse(t,.53,.585);break
        case 'loading':flap=13*s;wag=12*s;break
        case 'launch':{
          const prep=pulse(t,0,.28), jump=pulse(t,.22,.83)
          y=42*prep-142*jump+20*pulse(t,.78,1);stretch=1-.13*prep+.06*jump;flap=25*jump-12*prep;tilt=-6*jump;wag=20*jump;blink=1-.88*prep;break
        }
        case 'thinking':look=11*s;tilt=4*s;wag=-12*s;y=-14*a;break
        case 'download':wag=8*s;flap=8*s;break
        case 'image':flap=17*a;wag=14*s;y=-32*a;break
        case 'success':y=-89*pulse(t,.04,.65);blink=1-.88*pulse(t,.12,.7);flap=-24*a;wag=15*s;break
        case 'error':x=46*Math.sin(t*tau*3)*a;tilt=x/12;blink=1-.5*a;break
        case 'sleep':blink=.09;y=13*s;stretch=1+.035*s;flap=4*s;break
      }
      // Add a local gesture to the idle pose so breathing and tail motion
      // stay continuous. Never borrow launch, success or error animations.
      let wink=0,raise=0,hand=0,spark=0,extend=0
      if(gesture&&!reduced){
        const {name,t:p,side}=gesture
        blink+=ease(p/.12)*(1-ease((p-.86)/.14))*(1-blink)
        if(name==='point'){
          const prep=pulse(p,0,.12),dash=pulse(p,.075,.36),back=pulse(p,.72,.99)
          const reach=ease((p-.27)/.11)*(1-ease((p-.68)/.1))
          const tap=gesture.tap
          const stride=Math.sin(6*tau*p)*(dash+back)
          y+=32*prep-18*tap+20*pulse(p,.91,1)
          stretch+=-.1*prep+.07*dash-.06*pulse(p,.91,1)
          tilt+=12*dash-10*back+4*stride-6*reach-3*tap
          wag+=23*stride+10*reach
          flap+=28*stride-14*reach
          blink*=1-.9*prep-.92*pulse(p,.69,.75)
          wink=pulse(p,.54,.65)
          look+=11*reach
          raise=264*reach+88*tap
          hand=-14*reach+6*tap
          extend=.35*reach+.32*tap
          spark=tap
        }else if(name==='wink'){
          const up=ease(p/.24)*(1-ease((p-.64)/.33))
          const wave=Math.sin((p-.19)*tau*2.6)*up
          wink=ease((p-.12)/.1)*(1-ease((p-.51)/.14))
          raise=163*up+18*wave
          hand=15*up+34*wave
          y+=23*pulse(p,0,.18)-28*up
          tilt-=side*(7*up+1.6*wave)
          wag+=16*wave
          look+=side*9*up
          spark=pulse(p,.17,.66)
        }else if(name==='bounce'){
          const jump=(a,b)=>{const u=clamp((p-a)/(b-a));return 4*u*(1-u)}
          const prep=pulse(p,0,.205),air=jump(.16,.623),land=pulse(p,.59,.739),hop=jump(.687,.923)
          y+=37*prep-141*air+29*land-42*hop+9*pulse(p,.9,1)
          stretch+=-.13*prep+.045*air-.1*land-.032*pulse(p,.9,1)
          flap+=55*air-24*(prep+land)+23*hop
          tilt+=side*(9*air-5*hop)
          wag+=21*Math.sin(2*tau*p)*pulse(p,0,1)
          blink*=1-.88*prep-.85*land
        }else if(name==='spout'){
          const prep=pulse(p,0,.21),puff=pulse(p,.135,.52),settle=pulse(p,.375,.87)
          y+=39*prep-35*puff+14*settle
          stretch+=-.13*prep+.08*puff-.04*settle
          flap+=39*puff-12*settle
          wag+=20*Math.sin(tau*p*2.4)*pulse(p,0,1)
          blink*=1-.91*prep-.86*pulse(p,.31,.68)
          if(!spray)spray=fountain(root)
          spray(p)
        }else if(name==='nod'){
          const dip=pulse(p,0,.36),lift=pulse(p,.18,.83)
          y=27*dip-38*lift+8*pulse(p,.72,1)
          tilt=side*(-4*dip+9*lift-2*pulse(p,.69,1))
          stretch=1-.07*dip+.035*lift
        }
      }
      if(spray&&(!gesture||gesture.name!=='spout'||reduced))spray(null)
      if(reduced){x=y=tilt=wag=flap=look=0;stretch=1;blink=state==='sleep'?.09:1}
      svg.firstElementChild.setAttribute('transform',originalTransform+' translate('+x+' '+y+') '+around(500,550,tilt,1,stretch))
      const wave=i=>state==='loading'&&!reduced?-82*pulse((t+1-i*.123)%1,0,.47):0
      const delay=wave(1)
      tail.setAttribute('transform','translate(0 '+delay+') '+around(377,375,wag)+' '+base)
      bars.forEach((bar,i)=>{
        bar.setAttribute('transform','translate(0 '+wave(i)+')')
        bar.setAttribute('fill',ink)
      })
      if(state==='download'){
        if(!tiles)tiles=downloadTiles(svg,bars)
        tiles(progress,ms,reduced)
        downloading=true
      }else if(downloading){
        tiles(null,ms,reduced)
        downloading=false
      }
      eyes.forEach((eye,i)=>{
        eye.setAttribute('fill',state==='image'?paint.eyes:paper)
        const height=gesture?.side===(i?1:-1)?blink*(1-.91*wink):blink
        eye.setAttribute('transform','translate('+look+' '+wave(i*2+1)+') '+around(500,cy,0,1,height))
      })
      const alt=state==='thinking'&&!reduced?11*s:0
      const fin=side=>{
        const near=gesture?.side===side
        return (near?'translate(0 '+(-raise)+') ':'')+around(109,658,flap-side*alt+(near?hand:0),1,near?1+extend:1)
      }
      left.setAttribute('transform',fin(-1))
      right.setAttribute('transform',mirror+' '+fin(1))
      if(spark){
        const x=gesture.name==='point'?991:gesture.side===1?880:120
        stars.setAttribute('transform','translate('+x+' 207) scale('+(spark*.68)+') translate(-749 -198)')
      }else if(stars.hasAttribute('transform'))stars.removeAttribute('transform')
      ;[...stars.children].forEach((star,i)=>star.setAttribute('opacity',state==='image'?(reduced?1:pulse(t,.04+i*.3,.68+i*.3)):i?0:spark))
      check.setAttribute('opacity',state==='success'?1:0)
      if(state==='success')Array.from(check.children).forEach((tile,i)=>{
        tile.setAttribute('opacity',reduced?1:ease((t-.24-i*.055)/.1))
      })
      warn.setAttribute('opacity',state==='error'?clamp(t*4):0)
      if(state==='intro'&&!reduced&&t<1){
        if(!morph)morph=terminal(root,paper,bars,eyes)
        morph(t)
        const flick=pulse(t,.33,.86)
        const offset=1-ease((t-.19)/.44)
        tail.setAttribute('transform','translate('+(-8*offset)+' '+(-52*offset)+') '+around(377,375,-17*flick+6*pulse(t,.76,1))+' '+base)
        const spread=ease((t-.54)/.28)
        left.setAttribute('transform',around(210,658,-14*flick,spread))
        right.setAttribute('transform',mirror+' '+around(210,658,-14*flick,spread))
      }else if(morph){morph(1);morph=null}
    }
  }
  const originalTransform=original.match(/<g transform="([^"]+)/)[1]
  return {mount,states,once,reactions,ease,pulse}
})()
// Each bar and the tail supplies one strand. The two cubic bends,
// elbow and tip stay in the same order from straight stroke to knot.
function createAccountMark(host){
 const flecks=document.getElementById('wl-flecks')
 const paint=WhaleMotion.mount(host)
 const root=host.querySelector('svg > g')
 const [tail,b0,b1,eye1,b2,b3,eye2,b4,left,right]=root.children
 const eyes=[eye1,eye2],bars=[b0,b1,b2,b3,b4]
 const ns=root.namespaceURI
 const group=document.createElementNS(ns,'g')
 group.setAttribute('fill','none')
 group.setAttribute('stroke-linejoin','round')
 group.setAttribute('stroke-linecap','round')
 group.setAttribute('stroke',host.dataset.theme==='dark'?'#f4f6ff':'#101114')
 group.setAttribute('data-mark','chatgpt')
 group.style.display='none'
 root.insertBefore(group,eye1)
 const mix=(a,b,k)=>a+(b-a)*k
 const ease=(t,a,b)=>{const v=Math.max(0,Math.min(1,(t-a)/(b-a)));return v*v*(3-2*v)}
 const pi=Math.PI
 const rotate=([x,y],a)=>[x*Math.cos(a)-y*Math.sin(a),x*Math.sin(a)+y*Math.cos(a)]
 const d=4.37,r=3.50,c=[r-d,-3.97]
 const v=Math.sqrt(r*r/(c[0]**2+c[1]**2)-.25)+Math.sqrt(3)/2
 const joint=rotate(c,pi/6).map(n=>n*v)
 const angle=Math.atan2(joint[1]-c[1],joint[0]-c[0])
 function curve(center,radius,start,end){
   const step=(end-start)/2,k=4/3*Math.tan(step/4)
   const at=(a,h=0)=>[center[0]+radius*(Math.cos(a)-h*Math.sin(a)),center[1]+radius*(Math.sin(a)+h*Math.cos(a))]
   return [at(start),at(start,k),at(start+step,-k),at(start+step),at(start+step,k),at(end,-k),at(end)]
 }
 const petal=[...curve(c,r,angle,-pi),[-d,0],[0,d/Math.sqrt(3)]]
 const ring=curve([0,0],241,-71*pi/180,-117*pi/180)
 ring.push(rotate([241,0],-121*pi/180),rotate([241,0],-124*pi/180))
 const point=(pair,rotation,unit)=>{const [x,y]=rotate(pair,rotation);return [500+x*unit,518+y*unit/.9862244501328109]}
 const tab=document.querySelector('#wl-direct svg')
 const pathData=pts=>'M'+pts[0]+' C'+pts.slice(1,7).join(' ')+' L'+pts[7]+' '+pts[8]
 const threads=[null,b3,b4,b2,b1,b0].map((bar,i)=>{
   const path=document.createElementNS(ns,'path')
   group.append(path)
   const width=bar?+bar.getAttribute('width'):0
   const x=bar?+bar.getAttribute('x')+width/2:327
   const top=bar?+bar.getAttribute('y')+width/2:281
   const bottom=bar?top+(+bar.getAttribute('height')-width):348
   const flipped=i>=1&&i<=3
   const line=[0,.11,.22,.33,.44,.55,.66,.84,1].map(f=>[x,mix(top,bottom,flipped?1-f:f)])
   const arc=ring.map(p=>point(p,i*pi/3,1))
   const knot=petal.map(p=>point(p,i*pi/3,39))
   // Use the final geometry of the mascot transition for the small account icon.
   if(tab && !tab.children[i]){
     const mark=document.createElementNS(ns,'path')
     mark.setAttribute('d',pathData(knot.map(pair=>pair.join(' '))))
     mark.setAttribute('stroke-width','51')
     tab.append(mark)
   }
   return t=>{
     const drift=ease(t,.085,.49),weave=ease(t,.315,.96)
     const pts=line.map((pair,j)=>pair.map((n,k)=>mix(mix(n,arc[j][k],drift),knot[j][k],weave)).map(n=>n.toFixed(2)).join(' '))
     path.setAttribute('stroke-width',mix(mix(width,62,i?drift:ease(t,.04,.33)),43,weave))
     path.setAttribute('d',pathData(pts))
   }
 })
 const shells=new Map()
 for(const part of [tail,left,right,...eyes]){
   const carrier=document.createElementNS(ns,'g')
   part.before(carrier);carrier.append(part);shells.set(part,carrier)
 }
 let drawn=-1
 function setShape(t){
   if(t===drawn)return
   drawn=t
   group.style.display=t===0?'none':''
   for(const bar of bars)bar.style.visibility=t===0?'':'hidden'
   if(!t){
     for(const carrier of shells.values())carrier.style.transform=''
     return
   }
   const tuck=ease(t,0,.31),blink=ease(t,.01,.185)
   const shrink=(el,x,y,dx,dy,a,k)=>{
     el=shells.get(el)
     el.style.transformOrigin=x+'px '+y+'px'
     el.style.transform='translate('+dx*k+'px,'+dy*k+'px) rotate('+a*k+'deg) scale('+(1-k)+')'
   }
   shrink(tail,322,298,21,18,20,ease(t,.01,.26))
   shrink(left,109,658,152,-70,-24,tuck)
   shrink(right,891,658,-152,-70,24,tuck)
   for(const eye of eyes){
     const cx=+eye.getAttribute('x')+(+eye.getAttribute('width'))/2
     shells.get(eye).style.transformOrigin=cx+'px 620px'
     shells.get(eye).style.transform='scale('+(1-ease(t,.105,.185))+','+(1-blink)+')'
   }
   const turn=22*Math.sin(pi*ease(t,.085,1))**2
   const scale=1-.072*Math.sin(pi*ease(t,0,.41))**2+.024*Math.sin(pi*ease(t,.77,1))**2
   group.setAttribute('transform','translate(500 518) rotate('+turn+') scale('+scale+') translate(-500 -518)')
   threads.forEach(fn=>fn(t))
 }
 return (state,ms,reduced,phase,gesture,progress=0)=>{
   paint(state,ms,progress,reduced,gesture)
   setShape(phase)
   flecks.style.opacity=String(1-ease(phase,.05,.6))
 }
}
function createAccountFlecks(){
  const box=document.getElementById('wl-flecks')
  const bits=[[9,42,4,2],[15,60,5,3],[21,33,3,1],[25,74,3,0],[74,26,5,2],[80,34,3,3],[88,51,4,1],[76,69,5,0],[83,64,3,2],[13,51,3,0]]
  const blues=['#1f66bc','#0c94db','#21c9ec','#1766c1']
  bits.forEach(([x,y,n,c],i)=>{
    const bit=document.createElement('i')
    bit.style.cssText='left:'+x+'%;top:'+y+'%;width:'+n+'px;height:'+n+'px;background:'+blues[c]+';animation-delay:-'+(i*.63)+'s;animation-duration:'+(1.8+i%4*.48)+'s'
    box.appendChild(bit)
  })
}
function connectWhaleLogo(){
  const mascot=document.getElementById('wl-mascot')
  const play=WhaleMotion.reactions(mascot)
  createAccountFlecks()
  let drawAccount,phase=0,goal,lastMorph=0
  const changeTime=920
  let disabled=false,busy=false
  let theme,mode='',start=0,request=0,last=-100
  let updating=false,progress=null,normal='idle',timer,previous,launchUntil=0
  function schedule(){
    if(!request&&!document.hidden)request=requestAnimationFrame(tick)
  }
  // Run once per offered version in this window, after the home view settles.
  const banner=document.getElementById('wl-home-update')
  const action=banner.querySelector('.wl-release-action')
  const seen=new Set()
  let offer='',cue=null
  function stopCue(){
    if(!cue)return
    cue=null
    delete mascot.dataset.pointing
    mascot.firstElementChild.style.transform=''
    action.style.removeProperty('--wl-point')
  }
  function pointToUpdate(now){
    if(!offer||(!cue&&seen.has(offer)))return false
    if(document.hidden||intro||disabled||busy||updating||mode!=='idle'||mascot.dataset.reaction||
       !mascot.offsetWidth||banner.disabled||!banner.offsetWidth||document.querySelector('dialog[open]')){
      stopCue()
      return false
    }
    if(!cue){
      seen.add(offer)
      // Continue from the visible pose, including the whale at the end
      // of the splash. Only restore the selected account mark on return.
      cue={start:now,from:phase}
      mascot.dataset.pointing=offer
    }
    const elapsed=now-cue.start
    const turn=cue.from*520
    const duration=3080
    if(elapsed>=turn+duration+goal*520){stopCue();return false}
    const {ease:smooth,pulse}=WhaleMotion
    const p=Math.max(0,Math.min(1,(elapsed-turn)/duration))
    const shape=cue.from*(1-smooth(elapsed/Math.max(1,turn)))+goal*smooth((elapsed-turn-duration)/520)
    // Measure the stationary button, moving only its artwork. This also
    // tracks a resize without moving the account controls or covering the CTA.
    const home=mascot.getBoundingClientRect(),target=action.getBoundingClientRect()
    const size=Math.min(108,home.width)
    const dx=target.left+target.width*.36-size*.39-home.left-home.width/2
    const dy=banner.getBoundingClientRect().bottom+size*.406-home.top-home.height/2
    const move=smooth((p-.085)/.25)-smooth((p-.735)/.24)
    const arc=4*move*(1-move)
    const x=dx*move+(p<.5?-15:18)*arc
    const y=dy*move-arc*(p<.5?13:5)
    const scale=1+(size/home.width-1)*move
    mascot.firstElementChild.style.transform='translate('+x+'px,'+y+'px) scale('+scale+')'
    const point={name:'point',side:1,t:p,tap:pulse(p,.38,.50)+pulse(p,.535,.655)}
    drawAccount('idle',Math.max(0,now-start),false,shape,point)
    action.style.setProperty('--wl-point',point.tap)
    return true
  }
  function renderMascot(now,allowCue=false){
    if((cue||allowCue)&&pointToUpdate(now))return
    if(updating){
      drawAccount(progress===null?'loading':'download',now,disabled,0,null,progress)
      return
    }
    // Keep the completed official mark still outside its short tap response.
    const gesture=play.read(now,phase!==goal)
    const state=phase===0&&!gesture?mode||'idle':'idle'
    drawAccount(state,phase===1?0:Math.max(0,now-start),disabled,phase,gesture)
  }
  function tick(now){
    request=0
    if(document.hidden||!drawAccount)return
    const still=disabled
    if(cue&&!mascot.offsetWidth)stopCue()
    if(updating){
      if(now-last>=25||still){last=now;renderMascot(now)}
    }else if(!intro&&mascot.offsetWidth&&(now-last>=40||still||cue||offer&&!seen.has(offer)||phase!==goal||mascot.dataset.reaction)){
      const dt=Math.max(0,now-lastMorph)
      phase=still?goal:phase+Math.sign(goal-phase)*Math.min(Math.abs(goal-phase),dt/changeTime)
      renderMascot(now,true)
      last=now
    }
    lastMorph=now
    if(!still&&(updating||(!intro&&mascot.offsetWidth&&(cue||phase!==1||goal!==1||mascot.dataset.reaction))))schedule()
  }
  function show(next){
    if(updating)return
    if(next!==mode){mode=next;start=performance.now();mascot.dataset.motion=next}
    last=-100
    schedule()
  }
  function once(name){
    play.stop()
    clearTimeout(timer)
    launchUntil=performance.now()+WhaleMotion.states[name][1]
    show(name)
    timer=setTimeout(()=>{launchUntil=0;show(normal)},WhaleMotion.states[name][1])
  }
  // The desktop shortcut is static. Start on the first visible WebView frame.
  let intro,started=false
  function finishIntro(){
    if(!intro)return
    cancelAnimationFrame(intro.request)
    intro.layer.remove()
    mascot.style.visibility=''
    lastMorph=performance.now()
    schedule()
    if(mode==='idle')start=performance.now()
    intro=null
    document.removeEventListener('keydown',skipIntro,true)
  }
  function skipIntro(e){
    if(e.key==='Enter'||e.key===' ')e.preventDefault()
    e.stopPropagation()
    finishIntro()
  }
  function playIntro(){
    if(disabled||document.hidden||intro||document.querySelector('dialog[open]'))return
    const layer=document.createElement('div')
    layer.className='wl-intro'
    layer.setAttribute('aria-hidden','true')
    const mark=document.createElement('div')
    mark.dataset.theme=theme
    layer.append(mark)
    document.getElementById('wl-app').append(layer)
    const draw=WhaleMotion.mount(mark)
    const duration=WhaleMotion.states.intro[1]
    let begin
    function animate(now){
      if(!intro||intro.layer!==layer)return
      if(begin===undefined)begin=now
      const ms=now-begin
      if(ms>=duration+390||document.hidden||disabled||document.querySelector('dialog[open]')){
        finishIntro()
        return
      }
      draw('intro',ms)
      if(ms>=duration){
        const box=mascot.getBoundingClientRect()
        const p=(ms-duration)/390, k=p*p*(3-2*p)
        layer.style.setProperty('--veil',1-k)
        if(box.width){
          const dx=box.x+box.width/2-innerWidth/2, dy=box.y+box.height/2-innerHeight/2
          mark.style.transform='translate('+dx*k+'px,'+dy*k+'px) scale('+(1-k+k*box.width/mark.offsetWidth)+')'
        }else mark.style.opacity=1-k
      }
      intro.request=requestAnimationFrame(animate)
    }
    draw('intro',0)
    phase=0
    drawAccount('idle',0,false,phase)
    mascot.style.visibility='hidden'
    intro={layer,request:requestAnimationFrame(animate)}
    layer.addEventListener('pointerdown',finishIntro)
    document.addEventListener('keydown',skipIntro,true)
  }
  // Only the first visible frame plays the full-screen introduction.
  // A tap never posts to the native bridge or replaces the home screen.
  mascot.addEventListener('click',event=>{
    if(disabled||intro||busy||cue||!mascot.offsetWidth||document.querySelector('dialog[open]'))return
    if(launchUntil&&mode!=='thinking')return
    if(mode==='thinking'){
      clearTimeout(timer)
      launchUntil=0
      show(normal)
    }
    play.tap(event,goal===1)
    schedule()
  })
  mascot.addEventListener('pointerenter',()=>{
    if(!disabled&&!busy&&!intro&&!cue&&!mascot.dataset.reaction&&phase===0&&goal===0&&mode==='idle')once('thinking')
  })
  // The launch surface can return from a secondary page without new bridge state.
  new ResizeObserver(()=>{if(!mascot.offsetWidth)play.stop();schedule()}).observe(mascot)
  document.addEventListener('visibilitychange',()=>{if(document.hidden){stopCue();play.stop();finishIntro()}})
  document.addEventListener('close',schedule,true)
  function sync(s,systemReduced){
    disabled=!!s.reduceMotion||systemReduced
    if(offer!==s.latest||disabled)stopCue()
    offer=s.latest||''
    if(offer&&(disabled||s.launcherUpdate))seen.add(offer)
    busy=!!(s.busy||s.code||s.authTitle||s.launcherUpdate)
    if(busy)play.stop()
    mascot.disabled=disabled
    if(disabled){play.stop();finishIntro()}
    const next=s.dark?'dark':'light'
    if(theme!==next){
      finishIntro()
      theme=next
      mascot.dataset.theme=theme
      drawAccount=createAccountMark(mascot)
    }
    const target=s.mode==='relay'?0:1
    if(goal!==target){
      stopCue()
      play.stop()
      mascot.setAttribute('aria-label',target?'轻触 ChatGPT 图标':'和小鲸鱼互动')
      if(goal===undefined||disabled||!mascot.offsetWidth&&!intro)phase=target
      goal=target
      lastMorph=performance.now()
    }
    if(disabled)phase=goal
    renderMascot(performance.now())
    normal=s.code||s.authTitle?'thinking':
      s.busy||s.probing||s.checking||s.usage?.state==='loading'?'loading':'idle'
    const result=s.switching?.message?s.switching.phase:''
    if(previous!==undefined&&previous!==result&&['failed','partial','done'].includes(result)){
      once(result==='done'?'success':'error')
    }else if(performance.now()>=launchUntil)show(normal)
    if(!started){started=true;if(!s.launcherUpdate)playIntro()}
    previous=result
    schedule()
  }
  document.addEventListener('visibilitychange',schedule)
  return {sync,respond:name=>{if(!disabled&&goal===0)once(name)},launch:()=>once('launch'),meter(value){
    if(!updating){
      stopCue()
      finishIntro()
      play.stop()
      clearTimeout(timer)
      launchUntil=0
      updating=true
    }
    progress=value
    mascot.dataset.motion=value===null?'loading':'download'
    last=-100
    schedule()
  },endMeter(){
    updating=false
    progress=null
    phase=goal
    mode=''
    show(normal)
    renderMascot(performance.now())
  }}
}
