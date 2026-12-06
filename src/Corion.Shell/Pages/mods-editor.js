(() => {
  'use strict';
  const chromeDefaults=Object.freeze({font:'modern',background:'',input:'',text:'',buttonRadius:6,addressRadius:6,hover:'',menu:'',divider:'',selectedTab:'',density:'normal',iconSize:16,textSize:12});
  const math=window.CorionCanvasLayout;
  let active=false, payload=null, draft=null, nativeBase=null, touched=false, saved=null;
  let selection=new Set(), drag=null, updateTimer=0, rendering=false, controls=null;
  let editorDeck=null,primaryId=null,resizeOverlay=null,guideVertical=null,guideHorizontal=null;
  let clientRevision=0;
  const clone=value=>JSON.parse(JSON.stringify(value));
  const slots=['back','forward','reload','split','vertical','favourites','zoom','shield','profile','mods','player','music','logins','dock','reminders','calculator','hunting','extensions','downloads','settings','menu','reader','logo'];
  const labels={hunting:'AI Hunting',favourites:'Favourites',logins:'Saved logins',dock:'Study dock',player:'Floating player',music:'Music finder',logo:'Homepage logo',shield:'Corion Shield',vertical:'Vertical tabs',split:'Split view'};
  const elementSelectors={wordmark:'.wordmark',date:'#clock-date',search:'.search',stats:'.shield-stats',notice:'.build-notice',credit:'.credit',decks:'#deck-switcher'};
  let clockRenderer;
  const clockDefaults={style:'digital',faceAsset:'',size:200,showNumbers:true,showSeconds:true,smoothHands:true,faceColor:'#181818',handColor:'#F5F5F5',accentColor:'#A77348',faceOpacity:1};
  const names={'wordmark':'Corion wordmark',date:'Date',search:'Homepage search',stats:'Blocked count',notice:'Early build notice',credit:'Attribution',decks:'Shortcut decks','music-widget':'Music widget',clock:'Clock & date',hero:'Logo & search',logo:'Homepage logo',add:'Add shortcut'};
  function modules() {
    const values=new Map();
    const clock=document.querySelector('.clock'),hero=document.querySelector('.brand-search');
    if(clock)values.set('clock',clock);if(hero)values.set('hero',hero);
    for(const [id,selector] of Object.entries(elementSelectors)){const el=document.querySelector(selector);if(el)values.set(id,el);}
    const logo=document.querySelector('#home-logo .logo');if(logo)values.set('logo',logo);
    const widget=document.getElementById('mods-music-widget');if(active&&widget)values.set('music-widget',widget);
    document.querySelectorAll('#quickbar .shortcut').forEach(el=>values.set(el.dataset.shortcutId||'add',el));
    return values;
  }
  function config(){return draft.customization;}
  function send(action,json={}) {
    if(!active||!payload||typeof window.CefSharp?.PostMessage!=='function')return;
    window.CefSharp.PostMessage({type:'corion.mods.edit',documentId:payload.documentId,token:payload.token,clientRevision,action,json:typeof json==='string'?json:JSON.stringify(json)});
  }
  function flush(){clearTimeout(updateTimer);updateTimer=0;if(active&&touched)send('update',draft);}
  function touch() {
    if(!active||rendering||payload.busy)return;
    if(controls)controls.message.textContent='';
    touched=true;clientRevision++;status({dirty:true});
    clearTimeout(updateTimer);updateTimer=setTimeout(flush,100);
  }
  function widgetViewport(){return payload?.musicWidgetViewport||{x:0,y:0,width:1,height:1};}
  function widgetMinimum(){return payload?.musicWidgetMinimum||{width:260/innerWidth,height:260/innerHeight};}
  function widgetRect(layout){
    const v=widgetViewport(),p=layout||{x:.66,y:.48,width:.32,height:.46};
    return {x:(p.x-v.x)/v.width*innerWidth,y:(p.y-v.y)/v.height*innerHeight,width:Math.max(widgetMinimum().width,p.width)/v.width*innerWidth,height:Math.max(widgetMinimum().height,p.height)/v.height*innerHeight};
  }
  function syncWidget(configuration){
    let el=document.getElementById('mods-music-widget');
    if(!active){el?.remove();return;}
    if(!el){el=document.createElement('div');el.id='mods-music-widget';el.className='mods-widget-proxy mods-placed';el.setAttribute('role','group');el.setAttribute('aria-label','Music widget position and size');
      const disc=document.createElement('span');disc.className='mods-widget-disc';disc.textContent='\u266b';disc.setAttribute('aria-hidden','true');
      const title=document.createElement('strong');title.textContent='Music widget';const hint=document.createElement('span');hint.textContent='Drag or resize - preview only';el.append(disc,title,hint);document.body.append(el);}
    const rect=widgetRect(configuration?.musicWidgetLayout);
    el.style.setProperty('--mods-left',rect.x+'px');el.style.setProperty('--mods-top',rect.y+'px');el.style.width=rect.width+'px';el.style.height=rect.height+'px';
  }
  function setPosition(id,rect) {
    if(id==='music-widget'){
      const v=widgetViewport();config().musicWidgetLayout={x:math.clamp(v.x+rect.x/innerWidth*v.width,-8,8),y:math.clamp(v.y+rect.y/innerHeight*v.height,-8,8),width:math.clamp(rect.width/innerWidth*v.width,.12,2),height:math.clamp(rect.height/innerHeight*v.height,.12,2)};return;
    }
    const p=math.normalize(id,rect,innerWidth,innerHeight);
    config().positions=config().positions.filter(item=>item.id!==id);config().positions.push(p);
  }
  // UI preview: opening the editor used to record every tile, the clock and the logo/search block as fixed
  // positions and save them even when nothing was moved, which froze the layout (tiles then sat on the logo).
  // Now only things you actually drag or resize get a saved position; everything else keeps the page layout.
  function seedPositions() {
    return;
    for(const [id,el] of modules()) {
      if(elementSelectors[id]||id==='logo'||id==='music-widget'||el.hidden||getComputedStyle(el).display==='none')continue;
      if(!config().positions.some(p=>p.id===id)){const r=el.getBoundingClientRect();setPosition(id,{x:r.left,y:r.top,width:r.width,height:r.height});}
    }
  }
  function applyPositions(configuration) {
    const legacy=!configuration;
    configuration=configuration||{positions:[],sizes:[],shortcuts:[],defaultShape:'soft'};
    document.documentElement.dataset.shortcutContainers=configuration.framelessShortcuts?'frameless':'framed';
    document.documentElement.dataset.searchSurface=configuration.solidSearchBar?'solid':'translucent';
    applyElements(configuration);
    syncWidget(configuration);
    for(const folder of document.querySelectorAll('#quickbar [data-folder-id]'))folder.hidden=!(configuration.homepageFolderIds||[]).includes(folder.dataset.folderId)&&((configuration.sidebarFolderIds||[]).includes(folder.dataset.folderId)||folder.dataset.sidebarPinned==='true');
    for(const [id,selector] of Object.entries(elementSelectors)){
      const el=document.querySelector(selector);if(!el)continue;
      let anchor=document.querySelector('[data-mods-anchor="'+id+'"]');
      const point=configuration.positions.some(p=>p.id===id);
      if(point&&!anchor){const r=el.getBoundingClientRect(),style=getComputedStyle(el);anchor=document.createElement('div');anchor.dataset.modsAnchor=id;anchor.setAttribute('aria-hidden','true');anchor.style.cssText='width:'+r.width+'px;height:'+r.height+'px;max-width:100%;flex-shrink:0;pointer-events:none;';anchor.style.margin=style.margin;el.before(anchor);}
      else if(!point&&anchor)anchor.remove();
    }
    applySizes(configuration);
    const items=modules();
    document.querySelector('#quickbar')?.classList.toggle('mods-free',configuration.positions.some(p=>items.has(p.id)&&p.id!=='clock'&&p.id!=='hero'));
    for(const [id,el] of items) {
      const point=id==='logo'||id==='music-widget'?null:configuration.positions.find(p=>p.id===id);
      if(id!=='music-widget')el.classList.toggle('mods-placed',!!point);
      if(active)el.dataset.modsId=id;else delete el.dataset.modsId;
      el.classList.toggle('mods-selected',active&&selection.has(id));
      if(legacy&&el.classList.contains('shortcut')){
        delete el.dataset.modsShape;el.style.removeProperty('--mods-tile-size');
      }
      else if(el.classList.contains('shortcut')){
        const shape=configuration.shortcuts.find(s=>s.id===id)?.shape||configuration.defaultShape;
        el.dataset.modsShape=shape;
        el.style.setProperty('--mods-tile-size',({small:56,regular:72,large:88}[draft?.appearance?.tileSize||saved?.tileSize||'regular']||72)+'px');
      }
      if(point){
        const r=el.getBoundingClientRect(),place=math.place(point,r,innerWidth,innerHeight);
        el.style.setProperty('--mods-left',place.x+'px');el.style.setProperty('--mods-top',place.y+'px');
      }
    }
    if(!active)separatePlacedTiles(items); // never fight a drag in the editor
    refreshResizeHandles();
  }
  // Saved positions are fractions of the free space, so tiles saved side by side in a wide window
  // squeeze together in a narrower one. Push any overlapping placed tile right (wrapping to the next
  // row at the window edge) so nothing covers anything. Only the display moves; saved values stay.
  function separatePlacedTiles(items) {
    const gap=12,tiles=[];
    for(const [,el] of items)if(el.classList.contains('mods-placed')&&(el.classList.contains('shortcut')||el.dataset.folderId)&&!el.hidden)tiles.push({el,r:rectOf(el)});
    tiles.sort((a,b)=>a.r.y-b.r.y||a.r.x-b.r.x);
    const done=[];
    for(const t of tiles){
      let {x,y}=t.r;const {width:w,height:h}=t.r;
      for(let guard=0;guard<200;guard++){
        const hit=done.find(o=>x<o.x+o.width+gap&&x+w+gap>o.x&&y<o.y+o.height+gap&&y+h+gap>o.y);
        if(!hit)break;
        x=hit.x+hit.width+gap;
        if(x+w>innerWidth-8){x=8;y=hit.y+hit.height+gap;}
      }
      if(x!==t.r.x||y!==t.r.y){t.el.style.setProperty('--mods-left',x+'px');t.el.style.setProperty('--mods-top',y+'px');}
      done.push({x,y,width:w,height:h});
    }
  }
  const rectOf=el=>{const r=el.getBoundingClientRect();return {x:r.left,y:r.top,width:r.width,height:r.height};};
  function shortcutItems(){return [...(payload?.shortcuts?.links||[]),...(payload?.shortcuts?.folders||[])];}
  function resizeTarget(id){const el=modules().get(id);return id==='music-widget'?el:id==='clock'?(draft?.customization?.clock?.style&&draft.customization.clock.style!=='digital'?document.querySelector('.corion-clock-shell'):document.getElementById('home-clock')):el?.classList.contains('shortcut')?el.querySelector('.shortcut-tile'):id==='logo'||elementSelectors[id]?el:null;}
  function aspectLocked(id){return id==='music-widget'?config().musicWidgetAspectLocked!==false:id==='clock'||id==='logo'||config().sizes.find(item=>item.id===id)?.aspectLocked!==false;}
  function moveId(id){return id==='logo'?'hero':id;}
  function limitsFor(id,start=rectOf(resizeTarget(id)),fontOverride=null) {
    if(id==='music-widget'){const v=widgetViewport(),m=widgetMinimum();return {minWidth:Math.max(.12,m.width)/v.width*innerWidth,minHeight:Math.max(.12,m.height)/v.height*innerHeight,maxWidth:Math.max(.12/v.width*innerWidth,innerWidth),maxHeight:Math.max(.12/v.height*innerHeight,innerHeight)};}
    if(elementSelectors[id])return {minWidth:48,minHeight:24,maxWidth:1200,maxHeight:400};
    if(id==='logo')return {minWidth:60,minHeight:60,maxWidth:320,maxHeight:320};
    if(id==='clock'){
      if(config().clock.style!=='digital')return {minWidth:96,minHeight:96,maxWidth:360,maxHeight:360};
      const font=fontOverride||parseFloat(getComputedStyle(document.querySelector('.clock-time')).fontSize);
      return {minWidth:Math.max(96,start.width*32/font),minHeight:Math.max(40,start.height*32/font),maxWidth:Math.min(960,start.width*160/font),maxHeight:Math.min(360,start.height*160/font)};
    }
    return {minWidth:48,minHeight:48,maxWidth:360,maxHeight:240};
  }
  function applySizes(configuration) {
    const sizes=configuration?.sizes||[];
    for(const [id,el] of modules()){
      const size=sizes.find(item=>item.id===id),target=resizeTarget(id);
      if(!target)continue;
      if(el.classList.contains('shortcut')){
        if(!size){delete el.dataset.modsSized;el.style.removeProperty('--mods-tile-width');el.style.removeProperty('--mods-tile-height');continue;}
        const fit=math.fitSize(size,Math.max(1,innerWidth),Math.max(1,innerHeight-24),size.aspectLocked!==false);
        el.dataset.modsSized='true';el.style.setProperty('--mods-tile-width',fit.width+'px');el.style.setProperty('--mods-tile-height',fit.height+'px');
      }else if(elementSelectors[id]){
        for(const key of ['width','height','box-sizing','min-width','min-height','max-width','max-height'])target.style.removeProperty(key);
        if(size){const fit=math.fitSize(size,Math.max(48,innerWidth-24),Math.max(24,innerHeight-24),size.aspectLocked!==false);target.style.width=fit.width+'px';target.style.height=fit.height+'px';target.style.boxSizing='border-box';target.style.minWidth='0';target.style.minHeight='0';target.style.maxWidth='none';target.style.maxHeight='none';}
        else {const anchor=document.querySelector('[data-mods-anchor="'+id+'"]');if(anchor)target.style.width=Math.min(parseFloat(anchor.style.width),Math.max(48,innerWidth-24))+'px';}
      }else if(id==='logo'){
        if(!size){delete el.dataset.modsSized;el.style.removeProperty('--mods-logo-width');el.style.removeProperty('--mods-logo-height');continue;}
        const fit=math.fitSize(size,Math.max(1,innerWidth-24),Math.max(1,innerHeight-140),true);
        el.dataset.modsSized='true';el.style.setProperty('--mods-logo-width',fit.width+'px');el.style.setProperty('--mods-logo-height',fit.height+'px');
      }else if(id==='clock'){
        if(configuration.clock?.style&&configuration.clock.style!=='digital'){const host=document.getElementById('home-clock');delete host.dataset.modsSized;for(const key of ['--mods-clock-width','--mods-clock-height','--mods-clock-font-size','--mods-clock-date-size','--mods-clock-date-gap'])host.style.removeProperty(key);continue;}
        if(!size){delete target.dataset.modsSized;for(const key of ['--mods-clock-width','--mods-clock-height','--mods-clock-font-size','--mods-clock-date-size','--mods-clock-date-gap'])target.style.removeProperty(key);continue;}
        const fit=math.fitSize(size,Math.max(1,innerWidth),Math.max(1,innerHeight-52),true),font=(size.fontSize||80)*fit.width/size.width;
        target.dataset.modsSized='true';target.style.setProperty('--mods-clock-width',fit.width+'px');target.style.setProperty('--mods-clock-height',fit.height+'px');target.style.setProperty('--mods-clock-font-size',Math.max(16,font)+'px');target.style.setProperty('--mods-clock-date-size',Math.max(12,font*.13)+'px');target.style.setProperty('--mods-clock-date-gap',Math.max(6,font*.12)+'px');
      }
    }
  }
  function hideGuides(){if(guideVertical)guideVertical.hidden=true;if(guideHorizontal)guideHorizontal.hidden=true;}
  function showGuides(value){
    if(!guideVertical){guideVertical=document.createElement('div');guideVertical.className='mods-guide mods-guide-vertical';guideHorizontal=document.createElement('div');guideHorizontal.className='mods-guide mods-guide-horizontal';document.body.append(guideVertical,guideHorizontal);}
    guideVertical.hidden=value.vertical===null;guideHorizontal.hidden=value.horizontal===null;
    if(value.vertical!==null)guideVertical.style.left=value.vertical+'px';if(value.horizontal!==null)guideHorizontal.style.top=value.horizontal+'px';
  }
  function refreshResizeHandles(){
    const target=active&&selection.has(primaryId)?resizeTarget(primaryId):null;
    if(!target||payload?.busy||target.closest('[hidden]')){resizeOverlay?.remove();resizeOverlay=null;return;}
    if(!resizeOverlay||resizeOverlay.dataset.resizeId!==primaryId){
      resizeOverlay?.remove();resizeOverlay=document.createElement('div');resizeOverlay.className='mods-resize-overlay';resizeOverlay.dataset.resizeId=primaryId;
      for(const [corner,name] of [['nw','top left'],['ne','top right'],['sw','bottom left'],['se','bottom right']]){
        const handle=document.createElement('button');handle.type='button';handle.className='mods-resize-handle';handle.dataset.resizeCorner=corner;handle.dataset.resizeId=primaryId;handle.setAttribute('aria-label','Resize '+titleFor(primaryId)+' from '+name);resizeOverlay.append(handle);
      }
      document.body.append(resizeOverlay);
    }
    const r=target.getBoundingClientRect();resizeOverlay.style.left=r.left+'px';resizeOverlay.style.top=r.top+'px';resizeOverlay.style.width=r.width+'px';resizeOverlay.style.height=r.height+'px';
  }
  function applyResize(id,rect,locked,startRect,startFont) {
    if(id==='music-widget'){setPosition(id,rect);applyPositions(config());updateSizeControls();touch();return;}
    if(id==='clock'&&config().clock.style!=='digital'){config().clock.size=math.clamp(Math.round(rect.width),96,360);renderCanvas();const parent=modules().get('clock'),actual=rectOf(resizeTarget(id)),pr=rectOf(parent);setPosition('clock',{...pr,x:pr.x+rect.x-actual.x,y:pr.y+rect.y-actual.y});applyPositions(config());updateSizeControls();touch();return;}
    const old=config().sizes.find(item=>item.id===id),bounds=limitsFor(id,startRect,startFont);
    // Gestures in a temporarily tiny viewport cannot replace an intended
    // saved size with metadata below native minimums.
    if(rect.width<bounds.minWidth-.01||rect.height<bounds.minHeight-.01)return;
    const size={id,width:Math.min(bounds.maxWidth,rect.width),height:Math.min(bounds.maxHeight,rect.height),aspectLocked:locked};
    if(id==='clock')size.fontSize=math.clamp((startFont||old?.fontSize||80)*rect.width/startRect.width,32,160);
    config().sizes=config().sizes.filter(item=>item.id!==id);config().sizes.push(size);
    applySizes(config());
    const target=resizeTarget(id),actual=rectOf(target),parent=modules().get(moveId(id)),parentRect=rectOf(parent);
    setPosition(moveId(id),{...parentRect,x:parentRect.x+rect.x-actual.x,y:parentRect.y+rect.y-actual.y});
    applyPositions(config());updateSizeControls();touch();
  }
  function updateSizeControls(){
    if(!controls?.sizeWidth)return;
    const target=selection.has(primaryId)?resizeTarget(primaryId):null,enabled=!!target&&!payload.busy;
    for(const input of [controls.sizeWidth,controls.sizeHeight,controls.aspectLock])input.disabled=!enabled;
    controls.resetSize.disabled=!enabled;
    if(!target)return;
    const r=rectOf(target),size=config().sizes.find(item=>item.id===primaryId),bounds=limitsFor(primaryId,r);
    controls.sizeWidth.value=Math.round(size?.width||r.width);controls.sizeHeight.value=Math.round(size?.height||r.height);
    controls.sizeWidth.min=Math.ceil(bounds.minWidth);controls.sizeWidth.max=Math.floor(bounds.maxWidth);controls.sizeHeight.min=Math.ceil(bounds.minHeight);controls.sizeHeight.max=Math.floor(bounds.maxHeight);
    controls.aspectLock.checked=aspectLocked(primaryId);controls.aspectLock.disabled=!enabled||primaryId==='clock'||primaryId==='logo';
  }
  function renderCanvas(assets=payload?.assets||[]) {
    if(!draft)return;
    applyClock(config(),payload?.clockFace);
    window.corionDashboard?.setModsVisuals(config(),assets);
    applyPositions(config());
    applyLogo(config().toolbarIcons.some(i=>i.slot==='logo'&&!i.asset.startsWith('builtin:'))?payload?.logo:null);
    applyWordmarkPicture(config().wordmarkPicture?payload?.wordmarkPicture:null);
  }
  function applyWordmarkPicture(source){
    const el=document.querySelector('#home-logo .wordmark');if(!el)return;
    if(source)el.style.setProperty('--wordmark-picture','url('+JSON.stringify(source)+')');else el.style.removeProperty('--wordmark-picture');
  }
  function applySaved(values) {
    saved=values;
    if(active)return;
    const cfg=values?.configuration||{positions:[],shortcuts:[],toolbarIcons:[],defaultShape:'soft'};
    applyClock(cfg,values?.clockFace);
    window.corionDashboard?.setModsVisuals(cfg,values?.assets||[]);
    applyPositions(values?.configuration);
    if(!values?.configuration)document.querySelectorAll('.shortcut[data-mods-shape]').forEach(el=>{delete el.dataset.modsShape;el.style.removeProperty('--mods-tile-size');});
    applyLogo(values?.logo);
    applyWordmarkPicture(values?.configuration?.wordmarkPicture?values?.wordmarkPicture:null);
  }
  function applyClock(configuration,face){
    if(!window.CorionClock)return;
    if(!clockRenderer)clockRenderer=window.CorionClock.create({host:document.getElementById('home-clock'),digital:document.getElementById('clock-time'),visible:()=>window.corionDashboard?.isActive?.()!==false&&!document.hidden&&!document.getElementById('home-clock').hidden,reducedMotion:()=>matchMedia('(prefers-reduced-motion: reduce)').matches||document.documentElement.hasAttribute('data-native-reduced-motion')});
    clockRenderer.apply({...clockDefaults,...configuration?.clock},configuration?.clock?.faceAsset?face||'':'');
  }
  function applyElements(configuration){
    for(const [id,selector] of Object.entries(elementSelectors)){
      const el=document.querySelector(selector);if(!el)continue;
      for(const key of ['color','font-size','font-family','opacity','background','border-radius'])el.style.removeProperty(key);
      el.classList.remove('mods-element-hidden','mods-element-ghost','mods-element-styled');
      const style=configuration?.elements?.find(e=>e.id===id);if(!style)continue;
      el.classList.add('mods-element-styled');
      // The wordmark's letters are its picture; a text color or box background would cover it.
      if(id==='wordmark'){el.style.fontSize=style.fontSize+'px';el.style.opacity=style.opacity;el.style.fontFamily=({modern:'"Segoe UI", sans-serif',mono:'Consolas, monospace',serif:'Georgia, serif'})[style.font]||'';if(style.hidden)el.classList.add(active?'mods-element-ghost':'mods-element-hidden');continue;}
      el.style.color=style.color;el.style.fontSize=style.fontSize+'px';el.style.opacity=style.opacity;
      el.style.fontFamily=({modern:'"Segoe UI", sans-serif',mono:'Consolas, monospace',serif:'Georgia, serif'})[style.font]||'';
      const hex=style.background||'#181818',alpha=Math.round((style.backgroundOpacity||0)*255).toString(16).padStart(2,'0');
      el.style.background=hex+alpha;el.style.borderRadius=style.radius+'px';
      if(style.hidden)el.classList.add(active?'mods-element-ghost':'mods-element-hidden');
    }
  }
  function selectedStyle(){
    if(!elementSelectors[primaryId])return null;
    let style=config().elements.find(e=>e.id===primaryId);
    if(!style){
      // Start from how the element looks now, so changing one value (say text size) does not repaint its colour, background or corners.
      const el=modules().get(primaryId),now=getComputedStyle(el),parts=value=>(String(value).match(/[\d.]+/g)||[]).map(Number);
      const hex=rgb=>'#'+rgb.slice(0,3).map(n=>Math.round(n).toString(16).padStart(2,'0')).join('').toUpperCase(),text=parts(now.color),fill=parts(now.backgroundColor);
      style={id:primaryId,color:text.length>=3?hex(text):'#F5F5F5',fontSize:Math.max(10,Math.min(96,parseFloat(now.fontSize)||16)),opacity:Math.max(.25,Math.min(1,parseFloat(now.opacity)||1)),font:'inherit',
        background:fill.length>=3?hex(fill):'#181818',backgroundOpacity:fill.length>=3?Math.max(0,Math.min(1,fill.length>3?fill[3]:1)):0,radius:Math.max(0,Math.min(48,parseFloat(now.borderTopLeftRadius)||0)),hidden:false};
      config().elements.push(style);
    }
    return style;
  }
  function applyLogo(source) {
    const logo=document.querySelector('.brand-search .logo'),image=logo?.querySelector('image');
    if(!image)return;
    if(!image.dataset.originalSource){image.dataset.originalSource=image.getAttribute('href');logo.dataset.originalViewbox=logo.getAttribute('viewBox');}
    image.setAttribute('href',source||image.dataset.originalSource);
    image.setAttribute('width',source?'64':'500');image.setAttribute('height',source?'64':'500');
    logo.setAttribute('viewBox',source?'0 0 64 64':logo.dataset.originalViewbox);
  }
  function titleFor(id) {return names[id]||shortcutItems().find(l=>l.id===id)?.name||id;}
  function selectedShortcuts(){return [...selection].filter(id=>shortcutItems().some(l=>l.id===id));}
  function updateSelection() {
    modules().forEach((el,id)=>el.classList.toggle('mods-selected',selection.has(id)));
    if(!controls)return;
    controls.selection.textContent=selection.size?Array.from(selection).map(titleFor).join(', '):'Select an element or drag to move it.';
    const ids=selectedShortcuts();
    controls.artButtons.forEach(button=>button.disabled=payload.busy||ids.length===0);
    controls.shapeHint.textContent=ids.length?'Shape applies to '+ids.length+' selected shortcut'+(ids.length===1?'':'s')+'.':'Shape applies to shortcuts without their own shape.';
    const link=shortcutItems().find(l=>l.id===ids[0]);
    const visual=config().shortcuts.find(s=>s.id===ids[0]);
    const asset=(payload.assets||[]).find(a=>a.id===(visual?.assetId||link?.appearance?.assetId));
    controls.cover.replaceChildren();
    if(asset?.coverUrl){const image=document.createElement('img');image.src=asset.coverUrl;image.alt='Selected shortcut artwork';controls.cover.append(image);}
    else if(link){controls.cover.textContent=link.name;}
    else controls.cover.textContent='Select a shortcut to preview its artwork.';
    if(controls.cropBindings)for(const binding of controls.cropBindings){
      binding.input.disabled=payload.busy||ids.length===0||!asset;
      binding.input.value=binding.read();
    }
    if(controls.elementBindings)for(const b of controls.elementBindings){const input=b.input||b.select;input.disabled=!elementSelectors[primaryId]||payload.busy;if(b.select)b.select.value=b.read();else if(input.type==='checkbox')input.checked=b.read();else input.value=b.read();}
    updateSizeControls();refreshResizeHandles();
  }
  function button(text,action,parent) {
    const b=document.createElement('button');b.type='button';b.textContent=text;b.addEventListener('click',action);parent.append(b);return b;
  }
  function row(parent){const el=document.createElement('div');el.className='mods-buttons';parent.append(el);return el;}
  function label(parent,text){const el=document.createElement('label');el.textContent=text;parent.append(el);return el;}
  function heading(parent,text){const el=document.createElement('h3');el.textContent=text;parent.append(el);}
  function hint(parent,text){const el=document.createElement('p');el.textContent=text;parent.append(el);}
  function choice(parent,text,values,read,write) {
    const lab=label(parent,text),select=document.createElement('select');select.setAttribute('aria-label',text);
    values.forEach(([value,title])=>{const o=document.createElement('option');o.value=value;o.textContent=title;select.append(o);});
    select.value=read();select.addEventListener('change',()=>{write(select.value);touch();});lab.append(select);return {select,read};
  }
  function check(parent,text,read,write) {
    const lab=label(parent,text);lab.className='mods-check';const input=document.createElement('input');input.type='checkbox';input.checked=read();
    lab.prepend(input);input.addEventListener('change',()=>{write(input.checked);touch();});return {input,read};
  }
  function range(parent,text,min,max,read,write) {
    const lab=label(parent,text),input=document.createElement('input');input.type='range';input.min=min;input.max=max;input.step='.01';input.value=read();input.setAttribute('aria-label',text);lab.append(input);
    input.addEventListener('input',()=>{write(+input.value);touch();});return {input,read};
  }
  function importMedia(target,extra={}) {flush();send('import',{target,...extra});}
  function setArtworkIcon() {
    for(const id of selectedShortcuts()) {
      const old=config().shortcuts.find(s=>s.id===id);
      config().shortcuts=config().shortcuts.filter(s=>s.id!==id);config().shortcuts.push({id,shape:old?.shape||'',kind:'icon',assetId:null});
    }
    renderCanvas();touch();updateSelection();
  }
  function cropValue(key,fallback) {
    const id=selectedShortcuts()[0],visual=config().shortcuts.find(s=>s.id===id);
    const base=shortcutItems().find(l=>l.id===id)?.appearance;
    return visual?.[key]??base?.[key]??fallback;
  }
  function updateCrop(key,value) {
    for(const id of selectedShortcuts()){
      const old=config().shortcuts.find(s=>s.id===id)||{id,shape:'',kind:'inherit',assetId:null};
      config().shortcuts=config().shortcuts.filter(s=>s.id!==id);config().shortcuts.push({...old,[key]:value});
    }
    renderCanvas();
  }
  function createUI() {
    const actions=document.createElement('div');actions.className='mods-actions';actions.setAttribute('aria-label','Corion Mods edit actions');
    const state=document.createElement('span');state.className='mods-state';state.textContent='Edit mode';actions.append(state);
    const inspector=document.createElement('aside');inspector.className='mods-inspector';inspector.setAttribute('aria-label','Corion Mods inspector');
    button('Controls',()=>inspector.hidden=!inspector.hidden,actions);
    const save=button('Save',()=>{flush();send('save',draft);},actions);save.className='mods-save';
    const cancel=button('Cancel',()=>send('cancel'),actions);
    const title=document.createElement('h2');title.textContent='Corion Mods';inspector.append(title);
    hint(inspector,'Drag to move; Ctrl-click selects a group. Drag a corner to resize. With the sidebar open, drag a folder beyond the left edge to move it there. Alt disables snapping.');
    button('Return sidebar folders to homepage',()=>{config().homepageFolderIds=(payload.shortcuts.folders||[]).map(folder=>folder.id);config().sidebarFolderIds=[];renderCanvas();touch();},inspector);
    const selectionLabel=document.createElement('p');selectionLabel.setAttribute('aria-live','polite');inspector.append(selectionLabel);
    const selectActions=row(inspector);
    button('Select all shortcuts',()=>{selection=new Set(shortcutItems().filter(l=>modules().has(l.id)).map(l=>l.id));primaryId=[...selection][0]||null;updateSelection();},selectActions);
    button('Clear selection',()=>{selection.clear();primaryId=null;updateSelection();},selectActions);
    const bindings=[];
    const target=choice(inspector,'Canvas element',[['','Choose an element'],...Object.keys(elementSelectors).map(id=>[id,names[id]])],()=>elementSelectors[primaryId]?primaryId:'',id=>{if(id)selectItem(id);});
    bindings.push(target);
    heading(inspector,'Selected element appearance');
    hint(inspector,'Select date, wordmark, search, blocked count, notice, credit or decks. Hidden elements remain selectable here.');
    const elementBindings=[];
    const styleRange=(name,key,min,max,fallback)=>{const binding=range(inspector,name,min,max,()=>config().elements.find(e=>e.id===primaryId)?.[key]??fallback,v=>{const st=selectedStyle();if(st){st[key]=v;renderCanvas();}});elementBindings.push(binding);bindings.push(binding);};
    const styleColor=(name,key,fallback)=>{const lab=label(inspector,name),input=document.createElement('input');input.type='color';input.setAttribute('aria-label',name);lab.append(input);const binding={input,read:()=>config().elements.find(e=>e.id===primaryId)?.[key]||fallback};input.addEventListener('input',()=>{const st=selectedStyle();if(st){st[key]=input.value.toUpperCase();renderCanvas();touch();}});elementBindings.push(binding);bindings.push(binding);};
    styleColor('Element text color','color','#F5F5F5');styleRange('Element text size','fontSize',10,96,16);
    styleRange('Element opacity','opacity',.25,1,1);styleColor('Element background','background','#181818');styleRange('Element background opacity','backgroundOpacity',0,1,0);styleRange('Element corners','radius',0,48,12);
    const font=choice(inspector,'Element font',[['inherit','Theme font'],['modern','Modern Sans'],['mono','Terminal Mono'],['serif','Roman Display']],()=>config().elements.find(e=>e.id===primaryId)?.font||'inherit',v=>{const st=selectedStyle();if(st){st.font=v;renderCanvas();}});elementBindings.push(font);bindings.push(font);
    const hidden=check(inspector,'Hide selected element',()=>!!config().elements.find(e=>e.id===primaryId)?.hidden,v=>{const st=selectedStyle();if(st){st.hidden=v;renderCanvas();}});elementBindings.push(hidden);bindings.push(hidden);
    button('Reset element appearance',()=>{config().elements=config().elements.filter(e=>e.id!==primaryId);renderCanvas();touch();updateSelection();},inspector);
    heading(inspector,'CORION letters picture');
    const wordmarkRow=row(inspector);button('Choose picture / GIF',()=>importMedia('wordmarkPicture'),wordmarkRow);
    button('Use cave horse',()=>{config().wordmarkPicture='';renderCanvas();touch();},wordmarkRow);

    if(payload.shortcuts.decks.length>1)bindings.push(choice(inspector,'Shortcut deck',payload.shortcuts.decks.map(d=>[d.id,d.name]),()=>editorDeck,
      id=>{editorDeck=id;selection.clear();window.corionDashboard?.previewDeck(id);seedPositions();renderCanvas();updateSelection();}));
    bindings.push(check(inspector,'Snap to 8-pixel grid (Alt: free)',()=>config().gridSnap,v=>config().gridSnap=v));
    const align=row(inspector);button('Center',()=>arrange('center'),align);button('Align left',()=>arrange('left'),align);
    button('Align top',()=>arrange('top'),align);button('Distribute',()=>arrange('distribute'),align);
    button('Reset positions',()=>{config().positions=[];applyPositions(config());seedPositions();renderCanvas();touch();},inspector);
    heading(inspector,'Selected element size');
    const dimensions=document.createElement('div');dimensions.className='mods-dimensions';inspector.append(dimensions);
    const dimension=(text,key)=>{const lab=label(dimensions,text),input=document.createElement('input');input.type='number';input.step='1';input.setAttribute('aria-label',text);lab.append(input);input.addEventListener('change',()=>{
      const target=resizeTarget(primaryId);if(!target)return;const start=rectOf(target),locked=aspectLocked(primaryId);
      let width=key==='width'?+input.value:start.width,height=key==='height'?+input.value:start.height;if(!Number.isFinite(width)||!Number.isFinite(height)){updateSizeControls();return;}
      if(locked){if(key==='width')height=width*start.height/start.width;else width=height*start.width/start.height;}
      const resized=math.resize(start,'se',width-start.width,height-start.height,limitsFor(primaryId,start),innerWidth,innerHeight,locked);
      applyResize(primaryId,resized,locked,start,primaryId==='clock'?parseFloat(getComputedStyle(document.querySelector('.clock-time')).fontSize):null);
    });return input;};
    const sizeWidth=dimension('Width (px)','width'),sizeHeight=dimension('Height (px)','height');
    const aspect=check(inspector,'Aspect ratio lock',()=>true,locked=>{const target=resizeTarget(primaryId);if(primaryId==='music-widget'){config().musicWidgetAspectLocked=locked;updateSizeControls();return;}if(target){const r=rectOf(target);config().sizes=config().sizes.filter(item=>item.id!==primaryId);config().sizes.push({id:primaryId,width:r.width,height:r.height,aspectLocked:locked});updateSizeControls();}});
    const resetSize=button('Reset size',()=>{if(!primaryId)return;if(primaryId==='music-widget'){config().musicWidgetLayout=null;renderCanvas();updateSelection();touch();return;}config().sizes=config().sizes.filter(item=>item.id!==primaryId);if(primaryId==='clock'&&config().clock.style!=='digital')config().clock.size=200;renderCanvas();updateSelection();touch();},inspector);
    bindings.push(check(inspector,'Frameless shortcuts',()=>!!config().framelessShortcuts,v=>{config().framelessShortcuts=v;renderCanvas();}));
    bindings.push(check(inspector,'Solid homepage search bar',()=>!!config().solidSearchBar,v=>{config().solidSearchBar=v;renderCanvas();}));
    heading(inspector,'Shortcut shapes');
    const shapeHint=document.createElement('p');inspector.append(shapeHint);
    const shapeGrid=document.createElement('div');shapeGrid.className='mods-shapes';
    for(const shape of ['soft','circle','square','rectangle','hexagon','star']){
      const b=button(shape==='soft'?'Rounded':shape[0].toUpperCase()+shape.slice(1),()=>{
        const ids=selectedShortcuts();
        if(!ids.length)config().defaultShape=shape;
        else for(const id of ids){const old=config().shortcuts.find(s=>s.id===id)||{id,kind:'inherit',assetId:null};
          config().shortcuts=config().shortcuts.filter(s=>s.id!==id);config().shortcuts.push({...old,shape});}
        renderCanvas();touch();updateSelection();
      },shapeGrid);b.dataset.shape=shape;const preview=document.createElement('i');preview.setAttribute('aria-hidden','true');b.prepend(preview);
    }
    inspector.append(shapeGrid);
    const cover=document.createElement('div');cover.className='mods-preview';inspector.append(cover);
    const art=row(inspector);const artButtons=[
      button('Picture',()=>importMedia('shortcutImage',{ids:selectedShortcuts()}),art),
      button('GIF / video',()=>importMedia('shortcutVideo',{ids:selectedShortcuts()}),art),
      button('Website icon',setArtworkIcon,art)];
    const cropBindings=[
      range(inspector,'Artwork focus X',0,1,()=>cropValue('focalX',.5),v=>updateCrop('focalX',v)),
      range(inspector,'Artwork focus Y',0,1,()=>cropValue('focalY',.5),v=>updateCrop('focalY',v)),
      range(inspector,'Artwork zoom',1,3,()=>cropValue('zoom',1),v=>updateCrop('zoom',v))];
    bindings.push(...cropBindings);
    heading(inspector,'Clock face & layout');
    bindings.push(choice(inspector,'Clock style',[['digital','Digital'],['watch','Analog watch'],['wall','Wall clock']],()=>config().clock.style,v=>{config().clock.style=v;renderCanvas();}));
    bindings.push(range(inspector,'Clock face diameter',96,360,()=>config().clock.size,v=>{config().clock.size=Math.round(v);renderCanvas();}));
    bindings.push(check(inspector,'Clock numbers',()=>config().clock.showNumbers,v=>{config().clock.showNumbers=v;renderCanvas();}));
    bindings.push(check(inspector,'Clock second hand',()=>config().clock.showSeconds,v=>{config().clock.showSeconds=v;renderCanvas();}));
    bindings.push(check(inspector,'Smooth clock hands',()=>config().clock.smoothHands,v=>{config().clock.smoothHands=v;renderCanvas();}));
    for(const [key,text] of [['faceColor','Clock dial color'],['handColor','Clock hand color'],['accentColor','Clock accent color']]){
      const lab=label(inspector,text),input=document.createElement('input');input.type='color';input.setAttribute('aria-label',text);lab.append(input);const binding={input,read:()=>config().clock[key]};bindings.push(binding);
      input.addEventListener('input',()=>{config().clock[key]=input.value.toUpperCase();renderCanvas();touch();});
    }
    bindings.push(range(inspector,'Clock face opacity',0,1,()=>config().clock.faceOpacity,v=>{config().clock.faceOpacity=v;renderCanvas();}));
    const faces=row(inspector);button('Clock picture / GIF',()=>importMedia('clockFace'),faces);button('Remove clock picture',()=>{config().clock.faceAsset='';renderCanvas();touch();},faces);
    const designs=row(inspector);button('Import clock design',()=>importMedia('clockDesign'),designs);button('Export clock design',()=>{flush();send('clock.export');},designs);
    hint(inspector,'Clock designs are local JSON presets. Pictures and GIFs are chosen separately; script-based skins are not loaded.');
    bindings.push(choice(inspector,'Clock font',[['modern','Modern Sans'],['mono','Terminal Mono'],['serif','Roman Display']],()=>draft.appearance.clockFont,v=>{draft.appearance.clockFont=v;draft.clockFont=v;}));
    bindings.push(choice(inspector,'Time format',[['24','24-hour (Military Time)'],['12','12-hour (AM/PM)']],()=>draft.appearance.clockFormat||'24',v=>draft.appearance.clockFormat=v));
    bindings.push(choice(inspector,'Clock size',[['small','Small'],['regular','Regular'],['large','Large']],()=>draft.appearance.clockSize,v=>draft.appearance.clockSize=v));
    bindings.push(choice(inspector,'Tile size',[['small','Small'],['regular','Regular'],['large','Large']],()=>draft.appearance.tileSize,v=>draft.appearance.tileSize=v));
    bindings.push(choice(inspector,'Motion',[['automatic','Automatic while visible'],['hover','On hover'],['still','Still posters']],()=>draft.appearance.playback,v=>draft.appearance.playback=v));
    heading(inspector,'Homepage and readability');
    const apChoice=(text,key,values)=>bindings.push(choice(inspector,text,values,()=>draft.appearance[key],v=>draft.appearance[key]=v));
    const apFlag=(text,key)=>bindings.push(check(inspector,text,()=>!!draft.appearance[key],v=>draft.appearance[key]=v));
    apFlag('Show homepage logo','showLogo');apFlag('Show clock and date','showClock');
    apFlag('Show quick links','showShortcuts');apFlag('Show blocked count','showBlockedCount');
    apFlag('Opaque clock text backing','readabilityBacking');apFlag('Digital clock seconds','clockSeconds');
    apChoice('Date density','dateDensity',[['full','Full date'],['compact','Compact date']]);
    apChoice('Search width','searchWidth',[['compact','Compact'],['standard','Standard'],['wide','Wide']]);
    apChoice('Shortcut spacing','tileSpacing',[['compact','Compact'],['regular','Regular'],['roomy','Roomy']]);
    apChoice('Shortcut labels','tileLabels',[['below','Below'],['overlay','Overlay'],['hidden','Hidden']]);
    apChoice('Simultaneous shortcut animations','animationConcurrency',[[1,'1'],[2,'2'],[4,'4'],[8,'8'],[28,'28']].map(([n,t])=>[String(n),t]));
    // Number values stay numeric in the validated preset schema.
    bindings.at(-1).select.addEventListener('change',()=>draft.appearance.animationConcurrency=+draft.appearance.animationConcurrency);
    apFlag('Reduce animation on battery','batterySaver');
    apChoice('Battery animation mode','batteryPlayback',[['still','Still'],['hover','On hover']]);
    apChoice('Surface palette','theme',[['light','Light'],['charcoal','Charcoal'],['black','True black'],['stone','Warm stone']]);
    apChoice('Contrast','contrast',[['normal','Normal'],['high','High']]);
    apChoice('Tab surface','tabSurface',[['detached','Detached'],['square','Square'],['soft','Soft']]);
    apChoice('Bookmark labels','bookmarkDisplay',[['icons','Icons'],['short','Short'],['full','Full']]);
    apChoice('Vertical tab display','verticalRailMode',[['expanded','Expanded'],['rail','Icon rail'],['auto','Automatic']]);
    apFlag('Tab thumbnail previews','tabPreviews');
    const apColor=(text,key)=>{const lab=label(inspector,text),input=document.createElement('input');input.type='color';input.setAttribute('aria-label',text);lab.append(input);bindings.push({input,read:()=>draft.appearance[key]});input.addEventListener('input',()=>{draft.appearance[key]=input.value.toUpperCase();touch();});};
    apColor('Focus accent','focusAccent');apColor('Selected tab accent','tabAccent');
    heading(inspector,'Downloads');
    apColor('Download progress color','downloadAccent');
    const rgbLabel=label(inspector,'Download RGB (#RRGGBB)'),rgb=document.createElement('input');rgb.type='text';rgb.maxLength=7;rgb.setAttribute('aria-label','Download RGB (#RRGGBB)');rgbLabel.append(rgb);bindings.push({input:rgb,read:()=>draft.appearance.downloadAccent});
    rgb.addEventListener('change',()=>{if(/^#[0-9a-f]{6}$/i.test(rgb.value)){draft.appearance.downloadAccent=rgb.value.toUpperCase();refreshControls();touch();}else{controls.message.textContent='Use a color such as #E53935.';rgb.value=draft.appearance.downloadAccent;}});
    heading(inspector,'Sidebar');
    hint(inspector,'Reset returns open sidebar tabs to the top row immediately. It does not close websites. Folder placement is edited on the canvas.');
    button('Return sidebar tabs to top row',()=>{flush();send('sidebar.reset');},inspector);
    heading(inspector,'Browser interface');
    bindings.push(choice(inspector,'Browser interface font',[['modern','Modern Sans'],['mono','Terminal Mono'],['serif','Roman Display']],()=>config().chrome.font,v=>config().chrome.font=v));
    for(const [key,text,fallback] of [['background','Toolbar background color','#101010'],['input','Address field color','#090909'],['text','Browser text color','#F5F5F5'],
      ['hover','Button hover color','#282828'],['menu','Menus and pop-ups color','#181818'],['divider','Divider lines color','#333333'],['selectedTab','Selected tab color','#303030']]){
      const lab=label(inspector,text),input=document.createElement('input');input.type='color';input.setAttribute('aria-label',text);lab.append(input);bindings.push({input,read:()=>config().chrome[key]||fallback});
      input.addEventListener('input',()=>{config().chrome[key]=input.value.toUpperCase();touch();});
    }
    bindings.push(range(inspector,'Toolbar button corners',0,12,()=>config().chrome.buttonRadius,v=>config().chrome.buttonRadius=v));
    bindings.push(range(inspector,'Address field corners',0,16,()=>config().chrome.addressRadius,v=>config().chrome.addressRadius=v));
    bindings.push(choice(inspector,'Toolbar size',[['compact','Compact'],['normal','Normal'],['roomy','Roomy']],()=>config().chrome.density,v=>config().chrome.density=v));
    bindings.push(range(inspector,'Toolbar icon size',12,22,()=>config().chrome.iconSize,v=>config().chrome.iconSize=v));bindings.at(-1).input.step='1';
    bindings.push(range(inspector,'Browser text size',11,15,()=>config().chrome.textSize,v=>config().chrome.textSize=v));bindings.at(-1).input.step='1';
    button('Reset browser interface',()=>{config().chrome={...chromeDefaults};refreshControls();touch();},inspector);
    hint(inspector,'Colors and type preview in the native toolbar. High Contrast keeps its readable palette. Reset restores your theme.');
    heading(inspector,'Wallpaper & color');
    const wallpaperPreview=document.createElement('div');wallpaperPreview.className='mods-preview';inspector.append(wallpaperPreview);
    const wall=row(inspector);button('Choose background',()=>importMedia('wallpaper'),wall);
    button('Cave background',()=>{draft.modBackground='';draft.appearance.backgroundAsset='';touch();},wall);
    bindings.push(range(inspector,'Background dim',0,.85,()=>draft.appearance.backgroundDim,v=>{draft.appearance.backgroundDim=v;draft.backgroundDim=v;}));
    bindings.push(range(inspector,'Wallpaper focal X',0,1,()=>draft.appearance.wallpaperX,v=>draft.appearance.wallpaperX=v));
    bindings.push(range(inspector,'Wallpaper focal Y',0,1,()=>draft.appearance.wallpaperY,v=>draft.appearance.wallpaperY=v));
    const color=label(inspector,'UI accent'),colorInput=document.createElement('input');colorInput.type='color';colorInput.setAttribute('aria-label','UI accent');colorInput.value=draft.uiAccentColor||'#ffffff';color.append(colorInput);
    colorInput.addEventListener('input',()=>{draft.uiAccentColor=colorInput.value.toUpperCase();touch();});
    button('Reset accent',()=>{draft.uiAccentColor='';colorInput.value='#ffffff';touch();},inspector);
    bindings.push(check(inspector,'Show version beside the tab dropdown',()=>!!config().showVersionInToolbar,v=>config().showVersionInToolbar=v));
    heading(inspector,'Ambient music');
    button('Position music widget',()=>selectItem('music-widget'),inspector);
    button('Reset music widget position and size',()=>{config().musicWidgetLayout=null;renderCanvas();touch();},inspector);
    bindings.push(check(inspector,'Show music widget',()=>draft.musicWidgetEnabled!==false,v=>draft.musicWidgetEnabled=v));
    hint(inspector,'Choose a local MP3, then press Preview. Sample playback uses Corion’s ambient player.');
    const audio=row(inspector);button('Choose MP3',()=>importMedia('audio'),audio);const audioPlay=button('Preview / stop',()=>{flush();send('sound',{private:false});},audio);
    button('Remove',()=>{draft.modAmbientTrack='';draft.modAudioEnabled=false;touch();},audio);
    bindings.push(check(inspector,'Enable ambient sound',()=>draft.modAudioEnabled,v=>draft.modAudioEnabled=v));
    bindings.push(check(inspector,'Mute',()=>draft.modAudioMuted,v=>draft.modAudioMuted=v));
    bindings.push(check(inspector,'Loop',()=>draft.modAudioLoop!==false,v=>draft.modAudioLoop=v));
    bindings.push(range(inspector,'Volume',0,1,()=>draft.modAudioVolume,v=>draft.modAudioVolume=v));
    bindings.push(choice(inspector,'Play on',[['home','Homepage'],['all','All sites'],['hosts','Selected sites']],()=>draft.modAudioScope,v=>draft.modAudioScope=v));
    const hostsLabel=label(inspector,'Selected hosts (comma separated)'),hosts=document.createElement('input');hosts.type='text';hosts.maxLength=8192;hosts.value=draft.modAudioHosts.join(', ');hostsLabel.append(hosts);
    hosts.addEventListener('change',()=>{draft.modAudioHosts=hosts.value.split(',').map(v=>v.trim().toLowerCase()).filter(Boolean);touch();});
    heading(inspector,'Private Tab sound');
    const privateActions=row(inspector);button('Choose private MP3',()=>importMedia('privateAudio'),privateActions);
    button('Preview / stop',()=>{flush();send('sound',{private:true});},privateActions);
    button('Remove',()=>{draft.privateAmbientTrack='';draft.privateAudioEnabled=false;touch();},privateActions);
    bindings.push(check(inspector,'Enable on Private Cave homepage',()=>draft.privateAudioEnabled,v=>draft.privateAudioEnabled=v));
    bindings.push(check(inspector,'Mute private sound',()=>draft.privateAudioMuted,v=>draft.privateAudioMuted=v));
    bindings.push(check(inspector,'Loop private sound',()=>draft.privateAudioLoop!==false,v=>draft.privateAudioLoop=v));
    bindings.push(range(inspector,'Private volume',0,1,()=>draft.privateAudioVolume,v=>draft.privateAudioVolume=v));
    heading(inspector,'Toolbar icons');
    hint(inspector,'PNG/JPG · 1 MiB · 16–512 pixels. Button size and status indicators stay fixed.');
    const slotLabel=label(inspector,'Control'),slot=document.createElement('select');
    for(const id of slots){const option=document.createElement('option');option.value=id;option.textContent=labels[id]||id[0].toUpperCase()+id.slice(1);slot.append(option);}slotLabel.append(slot);
    const iconPreview=document.createElement('div');iconPreview.className='mods-preview mods-icon-preview';inspector.append(iconPreview);
    const iconActions=row(inspector);button('Choose icon',()=>importMedia('toolbar',{slot:slot.value}),iconActions);
    const builtin=choice(inspector,'Built-in glyph',[['','Choose a glyph'],...slots.filter(id=>id!=='logo').map(id=>[id,labels[id]||id])],
      ()=>config().toolbarIcons.find(i=>i.slot===slot.value)?.asset?.startsWith('builtin:')?config().toolbarIcons.find(i=>i.slot===slot.value).asset.slice(8):'',
      id=>{
        if(slot.value==='logo'||!id)return;
        config().toolbarIcons=config().toolbarIcons.filter(i=>i.slot!==slot.value);config().toolbarIcons.push({slot:slot.value,asset:'builtin:'+id});
        refreshIconPreview();
      });
    bindings.push(builtin);
    button('Built-in icon',()=>{config().toolbarIcons=config().toolbarIcons.filter(i=>i.slot!==slot.value);refreshIconPreview();touch();},iconActions);
    button('Reset all icons',()=>{config().toolbarIcons=[];refreshIconPreview();touch();},iconActions);
    slot.addEventListener('change',refreshIconPreview);
    heading(inspector,'Tab background');
    hint(inspector,'Image or MP4 up to 10 seconds / 20 MiB. The selected tab plays muted; other tabs show its poster.');
    const tabPreview=document.createElement('div');tabPreview.className='mods-preview';inspector.append(tabPreview);
    const tabActions=row(inspector);button('Picture',()=>importMedia('tabImage'),tabActions);button('MP4 loop',()=>importMedia('tabVideo'),tabActions);
    button('Reset tab background',()=>{config().tabSkin={image:'',video:'',dim:.65};touch();},tabActions);
    bindings.push(range(inspector,'Tab dim',.55,.9,()=>config().tabSkin.dim,v=>config().tabSkin.dim=v));
    heading(inspector,'Named appearance presets');
    hint(inspector,'Your existing presets remain available. Appearance presets include theme, clock, tiles and wallpaper references; canvas positions, artwork files, accounts and browsing data are excluded. Preview first; Save applies the design.');
    const presetError=document.createElement('p');presetError.setAttribute('role','status');inspector.append(presetError);
    const presetLabel=label(inspector,'Saved appearance preset'),presets=document.createElement('select');presets.setAttribute('aria-label','Saved appearance preset');presetLabel.append(presets);
    const nameLabel=label(inspector,'Preset name'),presetName=document.createElement('input');presetName.type='text';presetName.maxLength=80;presetName.value='My Corion';presetName.setAttribute('aria-label','Preset name');nameLabel.append(presetName);
    const presetActions=row(inspector);
    button('Preview appearance preset',()=>{const entry=(payload.presets||[]).find(p=>p.id===presets.value);if(!entry)return;draft.appearance=clone(entry.options);draft.modBackground=entry.options.backgroundAsset;presetName.value=entry.name;renderCanvas();refreshControls();touch();},presetActions);
    button('Save named appearance preset',()=>{flush();send('preset.save',{name:presetName.value});},presetActions);
    button('Delete named preset',()=>{flush();send('preset.remove',{id:presets.value});},presetActions);
    const presetFiles=row(inspector);
    button('Import appearance preset',()=>{flush();send('preset.import');},presetFiles);
    button('Export appearance preset',()=>{flush();send('preset.export',{name:presetName.value});},presetFiles);
    heading(inspector,'Saved design');
    button('Reload saved design',()=>send('reload'),inspector);
    button('Remove unused icons & tab artwork',()=>send('cleanup'),inspector);
    const message=document.createElement('div');message.className='mods-status';message.setAttribute('role','status');inspector.append(message);
    document.body.append(actions,inspector);
    controls={presets,presetName,presetError,elementBindings,actions,inspector,state,save,cancel,selection:selectionLabel,shapeHint,cover,artButtons,cropBindings,bindings,colorInput,hosts,slot,builtin,iconPreview,wallpaperPreview,tabPreview,message,audioPlay,sizeWidth,sizeHeight,aspectLock:aspect.input,resetSize};
    refreshIconPreview();updateSelection();
  }
  function refreshIconPreview() {
    if(!controls)return;
    const name=controls.slot.value,icon=payload.icons?.find(i=>i.slot===name);
    const assigned=config().toolbarIcons.find(i=>i.slot===name)?.asset;
    const glyphName=assigned?.startsWith('builtin:')?assigned.slice(8):name;
    if(controls.builtin)controls.builtin.select.disabled=payload.busy||name==='logo';
    if(controls.builtin)controls.builtin.select.value=controls.builtin.read();
    controls.iconPreview.replaceChildren();
    if(config().toolbarIcons.some(i=>i.slot===name)&&icon?.url){const img=document.createElement('img');img.src=icon.url;img.alt='Custom '+name+' icon';controls.iconPreview.append(img);}
    else{
      const svg=document.createElementNS('http://www.w3.org/2000/svg','svg');svg.setAttribute('viewBox','0 0 24 24');
      const path=document.createElementNS(svg.namespaceURI,'path');
      const paths={downloads:'M12 3v12m-5-5 5 5 5-5M4 17v4h16v-4',back:'m15 4-8 8 8 8',forward:'m9 4 8 8-8 8',logins:'M9 13a5 5 0 1 1 3-4l9 0v4h-3v3h-3',music:'M8 18V5l11-2v13M4 18a2 2 0 1 0 4 0 2 2 0 1 0-4 0M15 16a2 2 0 1 0 4 0 2 2 0 1 0-4 0',menu:'M3 5h18M3 12h18M3 19h18',favourites:'m12 2 3 7 8 1-6 5 2 8-7-4-7 4 2-8-6-5 8-1z',profile:'M12 2a4 4 0 1 1 0 8 4 4 0 1 1 0-8M4 22v-5c0-6 16-6 16 0v5'};
      path.setAttribute('d',paths[glyphName]||'M4 4h16v16H4zM8 8h8v8H8z');svg.append(path);controls.iconPreview.append(svg);
    }
    const text=document.createElement('span');text.textContent=labels[name]||name;controls.iconPreview.append(text);
  }
  function refreshControls() {
    if(!controls)return;
    rendering=true;
    for(const binding of controls.bindings){if(binding.select)binding.select.value=binding.read();else if(binding.input.type==='checkbox')binding.input.checked=binding.read();else binding.input.value=binding.read();}
    controls.presetError.textContent=payload.presetsError||'';
    const selectedPreset=controls.presets.value;controls.presets.replaceChildren();
    for(const entry of payload.presets||[]){const o=document.createElement('option');o.value=entry.id;o.textContent=entry.name;controls.presets.append(o);}if([...controls.presets.options].some(o=>o.value===selectedPreset))controls.presets.value=selectedPreset;
    controls.hosts.value=draft.modAudioHosts.join(', ');controls.colorInput.value=draft.uiAccentColor||'#ffffff';
    const showImage=(target,url,alt)=>{target.replaceChildren();if(url){const image=document.createElement('img');image.src=url;image.alt=alt;target.append(image);}};
    showImage(controls.wallpaperPreview,payload.wallpaper&&/\.(png|jpe?g|gif)$/i.test(payload.wallpaper)?payload.wallpaper:null,'Wallpaper preview');
    showImage(controls.tabPreview,payload.tabPoster,'Tab artwork preview');
    if(payload.wallpaper&&!controls.wallpaperPreview.firstChild)controls.wallpaperPreview.textContent='Video wallpaper is previewing on your homepage.';
    refreshIconPreview();updateSelection();rendering=false;status(payload);
  }
  function receive(values) {
    if(!values||values.documentId!==window.corionPresentation?.documentId||!values.token||!values.preferences)return;
    const first=!active||payload?.token!==values.token;
    const pending=!first&&!values.replaceDraft&&(values.clientRevision??0)<clientRevision;
    payload=values;
    if(!pending){
      nativeBase=clone(values.preferences);draft=clone(values.preferences);touched=false;
      clientRevision=values.clientRevision??0;
    }
    if(!draft.customization)draft.customization={schemaVersion:1,positions:[],sizes:[],shortcuts:[],toolbarIcons:[],defaultShape:'soft',gridSnap:true,tabSkin:{image:'',video:'',dim:.65}};
    if(!draft.customization.sizes)draft.customization.sizes=[];
    draft.customization.chrome={...chromeDefaults,...draft.customization.chrome};
    draft.customization.elements ||= [];draft.customization.clock={...clockDefaults,...draft.customization.clock};
    if(first){
      if(!saved)saved={configuration:clone(nativeBase.customization),assets:values.assets||[],clockFace:values.clockFace,wordmarkPicture:values.wordmarkPicture,logo:values.logo,tileSize:nativeBase.appearance.tileSize};
      selection.clear();primaryId=null;editorDeck=payload.shortcuts.selectedDeck;active=true;document.body.classList.add('mods-editing');window.corionDashboard?.dismissPanels();seedPositions();createUI();
    }
    if(!drag){if(!pending)seedPositions();renderCanvas();refreshControls();}
    else status({...values,dirty:true});
    if(values.message)controls.message.textContent=values.message;
  }
  function status(value={}) {
    if(!controls)return;
    const busy=value.busy??payload?.busy;
    controls.save.disabled=!!busy;controls.cancel.disabled=!!(value.saving??payload?.saving);
    controls.state.textContent=busy?(payload?.saving?'Saving…':'Importing…'):value.dirty||touched?'Unsaved':'Edit mode';
    controls.inspector.querySelectorAll('button,input,select').forEach(el=>el.disabled=!!busy);
    if(!busy)updateSelection();
    refreshIconPreview();
    if(value.message)controls.message.textContent=value.message;
  }
  function close() {
    document.getElementById('mods-music-widget')?.remove();
    clearTimeout(updateTimer);updateTimer=0;active=false;drag=null;selection.clear();primaryId=null;resizeOverlay?.remove();resizeOverlay=null;guideVertical?.remove();guideHorizontal?.remove();guideVertical=guideHorizontal=null;document.body.classList.remove('mods-editing');
    if(controls){controls.actions.remove();controls.inspector.remove();controls=null;}
    document.querySelectorAll('[data-mods-id]').forEach(el=>{delete el.dataset.modsId;el.classList.remove('mods-selected');});
    touched=false;payload=draft=nativeBase=null;if(saved)applySaved(saved);
    editorDeck=null;window.corionDashboard?.previewDeck(null);
  }
  function arrange(mode) {
    if(!active||!selection.size)return;
    const items=[...selection].map(id=>[id,modules().get(id)]).filter(([,el])=>el);
    const rects=items.map(([,el])=>el.getBoundingClientRect());
    const left=Math.min(...rects.map(r=>r.left)),top=Math.min(...rects.map(r=>r.top));
    const sorted=items.map(([id,el])=>({id,el,r:el.getBoundingClientRect()})).sort((a,b)=>a.r.left-b.r.left);
    const right=Math.max(...rects.map(r=>r.right)),bottom=Math.max(...rects.map(r=>r.bottom));
    const centerDelta=math.moveGroup(rects.map(r=>({x:r.left,y:r.top,width:r.width,height:r.height})),
      (innerWidth-(right-left))/2-left,(innerHeight-(bottom-top))/2-top,innerWidth,innerHeight);
    const gap=sorted.length>1?(right-left-sorted.reduce((sum,i)=>sum+i.r.width,0))/(sorted.length-1):0;
    let nextX=left;
    sorted.forEach((item,index)=>{
      let x=item.r.left,y=item.r.top;
      if(mode==='center'){x+=centerDelta.x;y+=centerDelta.y;}
      if(mode==='left')x=left;if(mode==='top')y=top;
      if(mode==='distribute'&&sorted.length>1){x=nextX;nextX+=item.r.width+gap;}
      setPosition(item.id,{x,y,width:item.r.width,height:item.r.height});
    });
    renderCanvas();touch();
  }
  document.addEventListener('pointerdown',event=>{
    if(!active||payload.busy||event.button!==0||event.target.closest('.mods-inspector,.mods-actions'))return;
    const handle=event.target.closest('[data-resize-corner]');
    if(handle){
      const id=handle.dataset.resizeId,target=resizeTarget(id);if(!target)return;
      const rect=rectOf(target),font=id==='clock'?parseFloat(getComputedStyle(document.querySelector('.clock-time')).fontSize):null;
      const parent=modules().get(moveId(id)),allowance=Math.max(0,rectOf(parent).height-rect.height);
      drag={kind:'resize',pointer:event.pointerId,element:handle,id,corner:handle.dataset.resizeCorner,x:event.clientX,y:event.clientY,rect,font,bounds:limitsFor(id,rect,font),locked:aspectLocked(id),viewportHeight:Math.max(1,innerHeight-allowance)};
      event.preventDefault();event.stopPropagation();handle.setPointerCapture(event.pointerId);hideGuides();return;
    }
    const el=event.target.closest('[data-mods-id]');if(!el){selection.clear();updateSelection();return;}
    const id=el.dataset.modsId;
    if(event.ctrlKey){if(selection.has(id))selection.delete(id);else selection.add(id);}
    else if(!selection.has(id))selection=new Set([id]);
    primaryId=selection.has(id)?id:[...selection][0]||null;updateSelection();if(!selection.has(id))return;
    event.preventDefault();el.setPointerCapture(event.pointerId);
    const items=[...new Set([...selection].map(moveId))].map(key=>({id:key,el:modules().get(key)})).filter(item=>item.el).map(item=>({...item,rect:item.el.getBoundingClientRect()}));
    drag={pointer:event.pointerId,element:el,x:event.clientX,y:event.clientY,items};
  },true);
  document.addEventListener('pointermove',event=>{
    if(!drag||drag.pointer!==event.pointerId)return;
    let dx=event.clientX-drag.x,dy=event.clientY-drag.y;
    if(config().gridSnap&&!event.altKey){dx=Math.round(dx/8)*8;dy=Math.round(dy/8)*8;}
    if(drag.kind==='resize'){
      let resized=math.resize(drag.rect,drag.corner,dx,dy,drag.bounds,innerWidth,drag.viewportHeight,drag.locked);
      const neighbours=[...modules()].filter(([id,el])=>id!==drag.id&&id!==moveId(drag.id)&&!el.closest('[hidden]')).map(([id,el])=>({id,...rectOf(el)}));
      const snapped=math.snapResize(resized,drag.corner,neighbours,innerWidth,drag.viewportHeight,event.altKey,drag.locked);
      resized=math.resize(drag.rect,drag.corner,(snapped.rect.width-drag.rect.width)*(drag.corner.includes('w')?-1:1),(snapped.rect.height-drag.rect.height)*(drag.corner.includes('n')?-1:1),drag.bounds,innerWidth,drag.viewportHeight,drag.locked);
      const aligned=(value,edge,center)=>value!==null&&(Math.abs(value-edge)<.1||Math.abs(value-center)<.1);
      showGuides({vertical:aligned(snapped.vertical,drag.corner.includes('w')?resized.x:resized.x+resized.width,resized.x+resized.width/2)?snapped.vertical:null,horizontal:aligned(snapped.horizontal,drag.corner.includes('n')?resized.y:resized.y+resized.height,resized.y+resized.height/2)?snapped.horizontal:null});
      applyResize(drag.id,resized,drag.locked,drag.rect,drag.font);event.preventDefault();return;
    }
    const delta=math.moveGroup(drag.items.map(i=>({x:i.rect.left,y:i.rect.top,width:i.rect.width,height:i.rect.height})),dx,dy,innerWidth,innerHeight);
    for(const item of drag.items)setPosition(item.id,{x:item.rect.left+delta.x,y:item.rect.top+delta.y,width:item.rect.width,height:item.rect.height});
    applyPositions(config());touch();event.preventDefault();
  },true);
  const endDrag = event => {
    if (drag?.pointer !== event.pointerId) return;
    if (event.type === 'pointerup' && drag.kind !== 'resize' && payload.sidebarOpen &&
        event.clientX < 0 && event.clientX >= -payload.sidebarWidth) {
      const folders = drag.items.map(item => item.id)
        .filter(id => (payload.shortcuts.folders || []).some(folder => folder.id === id));
      if (folders.length) {
        config().sidebarFolderIds = [...new Set([...(config().sidebarFolderIds || []), ...folders])];
        config().homepageFolderIds=(config().homepageFolderIds||[]).filter(id=>!folders.includes(id));
        touch(); applyPositions(config()); selection.clear(); primaryId = null;
        status({dirty:true, message:'Folder moved to sidebar. Save to keep it, or Cancel to return it.'});
      }
    }
    const element = drag.element; drag = null; hideGuides();
    if (element.hasPointerCapture?.(event.pointerId)) element.releasePointerCapture(event.pointerId);
    flush(); updateSizeControls(); refreshResizeHandles();
  };
  document.addEventListener('pointerup',endDrag,true);document.addEventListener('pointercancel',endDrag,true);
  document.addEventListener('dragstart',event=>{if(active&&event.target.closest('[data-mods-id]'))event.preventDefault();},true);
  document.addEventListener('click',event=>{if(active&&!event.target.closest('.mods-inspector,.mods-actions')){event.preventDefault();event.stopImmediatePropagation();}},true);
  document.addEventListener('contextmenu',event=>{if(active){event.preventDefault();event.stopImmediatePropagation();}},true);
  document.addEventListener('keydown',event=>{
    if(!active||event.target.closest('input,select,textarea'))return;
    if(event.ctrlKey&&event.key.toLowerCase()==='a'){selection=new Set(shortcutItems().filter(l=>modules().has(l.id)).map(l=>l.id));primaryId=[...selection][0]||null;updateSelection();event.preventDefault();}
    else if(event.key==='Escape'){selection.clear();primaryId=null;hideGuides();updateSelection();event.preventDefault();}
    else if(event.key.startsWith('Arrow')&&event.ctrlKey&&primaryId&&resizeTarget(primaryId)){
      const start=rectOf(resizeTarget(primaryId)),step=event.shiftKey?8:1,dx=event.key==='ArrowLeft'?-step:event.key==='ArrowRight'?step:0,dy=event.key==='ArrowUp'?-step:event.key==='ArrowDown'?step:0;
      const locked=aspectLocked(primaryId);
      const resized=math.resize(start,'se',dx,dy,limitsFor(primaryId,start),innerWidth,innerHeight,locked);
      applyResize(primaryId,resized,locked,start,primaryId==='clock'?parseFloat(getComputedStyle(document.querySelector('.clock-time')).fontSize):null);event.preventDefault();
    }
    else if(event.key.startsWith('Arrow')&&selection.size){
      const items=[...new Set([...selection].map(moveId))].map(id=>({id,el:modules().get(id)})).filter(i=>i.el).map(i=>({...i,rect:i.el.getBoundingClientRect()}));
      const step=event.shiftKey?8:1,dx=event.key==='ArrowLeft'?-step:event.key==='ArrowRight'?step:0,dy=event.key==='ArrowUp'?-step:event.key==='ArrowDown'?step:0;
      const delta=math.moveGroup(items.map(i=>({x:i.rect.left,y:i.rect.top,width:i.rect.width,height:i.rect.height})),dx,dy,innerWidth,innerHeight);
      for(const i of items)setPosition(i.id,{x:i.rect.left+delta.x,y:i.rect.top+delta.y,width:i.rect.width,height:i.rect.height});
      applyPositions(config());touch();event.preventDefault();
    }
  },true);
  let applying=false;
  const observer=new MutationObserver(()=>{if(applying)return;applying=true;requestAnimationFrame(()=>{
    try{if(active&&draft)applyPositions(config());else if(saved)applyPositions(saved.configuration);}
    finally{applying=false;}
  });});
  observer.observe(document.getElementById('quickbar'),{childList:true});
  addEventListener('resize',()=>{if(active)applyPositions(config());else if(saved)applyPositions(saved.configuration);});
  function selectItem(id) {
    if (!active || payload.busy || !modules().has(id)) return;
    selection = new Set([id]); primaryId = id; updateSelection();
  }
  function returnFolder(value){
    if(!active||payload.busy||value?.token!==payload.token||value.documentId!==payload.documentId||!Number.isFinite(value.x)||!Number.isFinite(value.y)||value.x<0||value.x>1||value.y<0||value.y>1)return false;
    const folder=(payload.shortcuts.folders||[]).find(folder=>folder.id===value.id);if(!folder)return false;
    if(editorDeck!==folder.deckId){editorDeck=folder.deckId;window.corionDashboard?.previewDeck(editorDeck);}
    config().sidebarFolderIds=(config().sidebarFolderIds||[]).filter(id=>id!==folder.id);
    config().homepageFolderIds=[...new Set([...(config().homepageFolderIds||[]),folder.id])];
    applyPositions(config());const el=modules().get(folder.id);if(!el)return false;
    const r=el.getBoundingClientRect();setPosition(folder.id,{x:value.x*innerWidth-r.width/2,y:value.y*innerHeight-r.height/2,width:r.width,height:r.height});
    selection=new Set([folder.id]);primaryId=folder.id;renderCanvas();touch();updateSelection();flush();
    status({dirty:true,message:'Folder returned to homepage. Save to keep it, or Cancel to restore its sidebar placement.'});return true;
  }
  function receiveWidgetLayout(value){
    if(!active||payload.busy||value?.token!==payload.token||value.documentId!==payload.documentId||!value.layout)return;
    config().musicWidgetLayout=value.layout;renderCanvas();touch();flush();
  }
  window.corionModsEditor=Object.freeze({clockState:()=>clockRenderer?.state(),setActive:active=>clockRenderer?.setActive(active),receiveWidgetLayout,returnFolder,receive,status,close,applySaved,selectItem,snapshot:()=>active?JSON.stringify(touched?draft:nativeBase):null});
})();
