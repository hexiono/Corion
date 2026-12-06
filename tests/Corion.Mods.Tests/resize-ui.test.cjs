const assert=require('node:assert/strict');const fs=require('node:fs');const path=require('node:path');const http=require('node:http');
const {chromium}=require(path.resolve('.tools/mods-ui-check/node_modules/playwright-core'));
const root=process.cwd(),preferences=JSON.parse(fs.readFileSync('obj/mods-check/preferences.json','utf8'));
const server=http.createServer((req,res)=>{const url=new URL(req.url,'http://localhost'),target=path.resolve(root,url.pathname.startsWith('/Pages/')?'src/Corion.Shell'+url.pathname:'.'+url.pathname);if(!target.startsWith(root+path.sep)){res.writeHead(403);return res.end();}fs.readFile(target,(error,data)=>{if(error){res.writeHead(404);return res.end();}res.setHeader('Content-Type',({'.html':'text/html','.js':'text/javascript','.css':'text/css','.png':'image/png','.jpg':'image/jpeg'})[path.extname(target)]||'application/octet-stream');res.end(data);});});
(async()=>{
 await new Promise(resolve=>server.listen(0,'127.0.0.1',resolve));const browser=await chromium.launch({headless:true,executablePath:'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',args:['--no-first-run']});
 try{
  const page=await browser.newPage({viewport:{width:1400,height:950}}),errors=[];page.on('pageerror',error=>errors.push(error.message));
  await page.addInitScript(()=>{window.testMessages=[];window.CefSharp={PostMessage:message=>window.testMessages.push(message)};});
  await page.goto('http://127.0.0.1:'+server.address().port+'/Pages/start.html');
  const documentId=await page.evaluate(()=>window.corionPresentation.documentId);
  const shortcuts={schemaVersion:2,revision:1,decks:[{id:'default',name:'Quick links'}],selectedDeck:'default',folders:[{id:'folder',name:'Research',deckId:'default',appearance:{kind:'icon'},showInSidebar:false}],links:[{id:'first',name:'First',url:'https://example.com/',deckId:'default',appearance:{kind:'icon'}},{id:'second',name:'Second',url:'https://example.org/',deckId:'default',appearance:{kind:'icon'}}]};
  const baseline=structuredClone(preferences);baseline.customization={schemaVersion:1,positions:[{id:'first',x:.1,y:.2},{id:'second',x:.25,y:.2},{id:'folder',x:.4,y:.2},{id:'hero',x:.4,y:.58},{id:'clock',x:.05,y:.8}],sizes:[],shortcuts:[],toolbarIcons:[],defaultShape:'soft',gridSnap:true,musicWidgetHidden:false,tabSkin:{image:'',video:'',dim:.65}};
  await page.evaluate(({documentId,shortcuts})=>{window.testShortcuts=shortcuts;window.corionDashboard.receiveShortcutMedia({documentId,requestId:'test',status:'snapshot',document:shortcuts,assets:[],readOnly:false});window.corionDashboard.setActive(true);},{documentId,shortcuts});
  assert.ok(await page.evaluate(()=>!!window.corionHomeFolders),'actual homepage loads its folder module');
  const reload=async()=>{await page.evaluate(({documentId,shortcuts,preferences})=>window.corionModsEditor.receive({documentId,token:'resize-check',preferences,shortcuts,assets:[],icons:[],busy:false,saving:false,replaceDraft:true,clientRevision:0,dirty:false}),{documentId,shortcuts,preferences:baseline});await page.waitForSelector('.mods-inspector');};
  const snapshot=()=>page.evaluate(()=>JSON.parse(window.corionModsEditor.snapshot()));
  const select=async selector=>{const box=await page.locator(selector).boundingBox();await page.mouse.click(box.x+box.width/2,box.y+Math.min(20,box.height/2));};
  const dragCorner=async(corner,dx,dy,alt=true,end=true)=>{const box=await page.locator('.mods-resize-handle[data-resize-corner="'+corner+'"]').boundingBox();if(alt)await page.keyboard.down('Alt');await page.mouse.move(box.x+6,box.y+6);await page.mouse.down();await page.mouse.move(box.x+6+dx,box.y+6+dy,{steps:5});if(end){await page.mouse.up();if(alt)await page.keyboard.up('Alt');}};
  await reload();assert.deepEqual((await snapshot()).customization.sizes,[],'opening is clean');
  for(const corner of ['nw','ne','sw','se']){
   await reload();await select('[data-shortcut-id="first"]');assert.equal(await page.locator('.mods-resize-handle').count(),4);
   const before=await page.locator('[data-shortcut-id="first"] .shortcut-tile').boundingBox();await dragCorner(corner,corner.includes('w')?-40:40,corner.includes('n')?-40:40);
   const after=await page.locator('[data-shortcut-id="first"] .shortcut-tile').boundingBox();assert.ok(after.width>before.width+30);assert.ok(Math.abs(after.width/after.height-before.width/before.height)<.01);
   assert.ok(Math.abs((corner.includes('w')?after.x+after.width:after.x)-(corner.includes('w')?before.x+before.width:before.x))<1,'opposite horizontal anchor '+corner);
   assert.ok(Math.abs((corner.includes('n')?after.y+after.height:after.y)-(corner.includes('n')?before.y+before.height:before.y))<1,'opposite vertical anchor '+corner);
  }
  await reload();await select('[data-shortcut-id="first"]');await page.getByLabel('Aspect ratio lock',{exact:true}).uncheck();
  await page.getByRole('spinbutton',{name:'Width (px)',exact:true}).fill('150');await page.getByRole('spinbutton',{name:'Width (px)',exact:true}).press('Tab');
  let size=(await snapshot()).customization.sizes.find(item=>item.id==='first');assert.equal(size.width,150);assert.equal(size.height,72);assert.equal(size.aspectLocked,false);
  await page.getByRole('button',{name:'Reset positions',exact:true}).click();assert.equal((await snapshot()).customization.sizes.find(item=>item.id==='first').width,150,'reset positions retains size');
  await page.getByRole('button',{name:'Reset size',exact:true}).click();assert.equal((await snapshot()).customization.sizes.length,0,'reset size removes only size');assert.ok((await snapshot()).customization.positions.length>0);
  await reload();await select('[data-shortcut-id="first"]');await page.getByLabel('Aspect ratio lock',{exact:true}).uncheck();
  const first=await page.locator('[data-shortcut-id="first"] .shortcut-tile').boundingBox(),second=await page.locator('[data-shortcut-id="second"] .shortcut-tile').boundingBox();
  await dragCorner('se',second.x-(first.x+first.width)-2,0,false,false);assert.equal(await page.locator('.mods-guide-vertical:not([hidden])').count(),1,'nearest edge shows guide');
  await page.screenshot({path:'obj/mods-check/resize-guides.png'});await page.mouse.up();assert.equal(await page.locator('.mods-guide-vertical:not([hidden])').count(),0,'guide dismisses after pointerup');
  let snapped=await page.locator('[data-shortcut-id="first"] .shortcut-tile').boundingBox();assert.ok(Math.abs(snapped.x+snapped.width-second.x)<1,JSON.stringify({first,second,snapped,size:(await snapshot()).customization.sizes}));
  await reload();await select('[data-shortcut-id="first"]');await page.getByLabel('Aspect ratio lock',{exact:true}).uncheck();
  await dragCorner('se',second.x-(first.x+first.width)-2,0,true,false);assert.equal(await page.locator('.mods-guide-vertical:not([hidden])').count(),0,'Alt hides guides');await page.mouse.up();await page.keyboard.up('Alt');
  snapped=await page.locator('[data-shortcut-id="first"] .shortcut-tile').boundingBox();assert.ok(Math.abs(snapped.x+snapped.width-(second.x-2))<1,'Alt skips guide and grid snap');
  for(const [id,selector,targetSelector] of [['folder','[data-shortcut-id="folder"]','[data-shortcut-id="folder"] .shortcut-tile'],['clock','.clock','#home-clock'],['logo','#home-logo .logo','#home-logo .logo']])for(const corner of ['nw','ne','sw','se']){
   await reload();const noticeFont=await page.locator('.build-notice').evaluate(node=>getComputedStyle(node).fontSize),searchFont=await page.locator('#search-input').evaluate(node=>getComputedStyle(node).fontSize);
   const originalLogo=await page.locator('#home-logo .logo').evaluate(node=>({viewBox:node.getAttribute('viewBox'),href:node.querySelector('image').getAttribute('href')}));
   await select(selector);const before=await page.locator(targetSelector).boundingBox();await dragCorner(corner,corner.includes('w')?-24:24,corner.includes('n')?-20:20);
   const after=await page.locator(targetSelector).boundingBox();size=(await snapshot()).customization.sizes.find(item=>item.id===id);assert.ok(size,id+' saves size '+corner);
   assert.ok(Math.abs((corner.includes('w')?after.x+after.width:after.x)-(corner.includes('w')?before.x+before.width:before.x))<1,id+' holds horizontal anchor '+corner);
   assert.ok(Math.abs((corner.includes('n')?after.y+after.height:after.y)-(corner.includes('n')?before.y+before.height:before.y))<1,id+' holds vertical anchor '+corner);
   if(id==='clock')assert.ok(size.fontSize>=32&&size.fontSize<=160);
   if(id==='logo'){assert.ok(size.width>=60&&size.width<=320);assert.deepEqual(await page.locator('#home-logo .logo').evaluate(node=>({viewBox:node.getAttribute('viewBox'),href:node.querySelector('image').getAttribute('href')})),originalLogo);}
   assert.equal(await page.locator('.build-notice').evaluate(node=>getComputedStyle(node).fontSize),noticeFont);assert.equal(await page.locator('#search-input').evaluate(node=>getComputedStyle(node).fontSize),searchFont);
  }
  await reload();await select('[data-shortcut-id="first"]');await page.keyboard.press('Control+ArrowRight');assert.ok((await snapshot()).customization.sizes.some(item=>item.id==='first'),'keyboard resizing saves dimensions');
  await page.getByLabel('Aspect ratio lock',{exact:true}).uncheck();await dragCorner('se',1000,1000);size=(await snapshot()).customization.sizes.find(item=>item.id==='first');assert.ok(size.width<=360&&size.height<=240);
  const intended=structuredClone(size);await page.setViewportSize({width:220,height:180});assert.deepEqual((await snapshot()).customization.sizes.find(item=>item.id==='first'),intended,'window fit retains intended size');await page.setViewportSize({width:1400,height:950});
  await page.getByRole('button',{name:'Save',exact:true}).click();assert.ok(await page.evaluate(()=>window.testMessages.some(item=>item.action==='save')));
  await page.evaluate(()=>window.corionModsEditor.close());assert.equal(await page.locator('.mods-resize-handle').count(),0);assert.equal(await page.locator('.mods-guide').count(),0);
  for(const scale of [1,1.5,2]){
   const narrow=await browser.newPage({viewport:{width:720,height:480},deviceScaleFactor:scale,reducedMotion:'reduce'});
   await narrow.addInitScript(()=>{window.testMessages=[];window.CefSharp={PostMessage:value=>window.testMessages.push(value)};});await narrow.goto('http://127.0.0.1:'+server.address().port+'/Pages/start.html');
   await narrow.evaluate(({shortcuts,preferences})=>{const documentId=window.corionPresentation.documentId;window.corionDashboard.receiveShortcutMedia({documentId,requestId:'test',status:'snapshot',document:shortcuts,assets:[],readOnly:false});window.corionDashboard.setActive(true);window.corionModsEditor.receive({documentId,token:'narrow-check',preferences,shortcuts,assets:[],icons:[],busy:false,dirty:false});},{shortcuts,preferences:baseline});
   const tile=narrow.locator('[data-shortcut-id="first"]'),before=await tile.boundingBox();await narrow.mouse.click(before.x+15,before.y+15);const handle=await narrow.locator('[data-resize-corner="se"]').boundingBox();await narrow.keyboard.down('Alt');await narrow.mouse.move(handle.x+6,handle.y+6);await narrow.mouse.down();await narrow.mouse.move(handle.x+36,handle.y+36);await narrow.mouse.up();await narrow.keyboard.up('Alt');
   const after=await tile.boundingBox();assert.ok(after.width>before.width&&after.x>=0&&after.y>=0&&after.x+after.width<=720&&after.y+after.height<=480,'narrow browser scale '+scale);await narrow.close();
  }
  await reload();
  await page.evaluate(()=>window.corionModsEditor.receive({documentId:window.corionPresentation.documentId,token:'resize-check',preferences:JSON.parse(window.corionModsEditor.snapshot()),shortcuts:window.testShortcuts,assets:[],icons:[],busy:false,saving:false,sidebarOpen:true,sidebarWidth:220}));
  const folder=page.locator('[data-folder-id="folder"]');const folderBox=await folder.boundingBox();
  await page.mouse.move(folderBox.x+20,folderBox.y+20);await page.mouse.down();await page.mouse.move(-70,folderBox.y+20,{steps:8});await page.mouse.up();
  assert.deepEqual((await snapshot()).customization.sidebarFolderIds,['folder'],'folder left-edge drop stages sidebar placement');assert.equal(await folder.isVisible(),false);
  await page.getByRole('button',{name:'Return sidebar folders to homepage',exact:true}).click();assert.deepEqual((await snapshot()).customization.sidebarFolderIds,[]);assert.equal(await folder.isVisible(),true);
  await page.evaluate(()=>window.corionModsEditor.close());
  await page.locator('[data-folder-id="folder"] .shortcut-options').click();await page.getByRole('menuitem',{name:'Change folder icon',exact:true}).click();
  assert.equal(await page.locator('#shortcut-url').isVisible(),false);await page.locator('#shortcut-artwork-kind').selectOption('image');await page.locator('#shortcut-pick-media').click();
  const pick=await page.evaluate(()=>window.testMessages.filter(message=>message.type==='corion.shortcuts.pick').at(-1));assert.ok(pick,'folder uses native picker');assert.equal(JSON.parse(pick.json).linkId,'folder');
  await page.evaluate(({pick})=>window.corionDashboard.receiveShortcutMedia({documentId:pick.documentId,requestId:pick.requestId,status:'imported',asset:{id:'a'.repeat(64),kind:'image',coverUrl:'file:///C:/corion-fixture.png',width:32,height:32,bytes:128}}),{pick});
  await page.locator('#shortcut-save').click();const iconSave=await page.evaluate(()=>window.testMessages.filter(message=>message.type==='corion.shortcuts.save').at(-1));assert.ok(iconSave,'folder icon emits save');assert.equal(JSON.parse(iconSave.json).folders[0].appearance.assetId,'a'.repeat(64));
  await page.evaluate(({iconSave})=>{
   const document=JSON.parse(iconSave.json);document.revision++;
   window.corionDashboard.receiveShortcutMedia({documentId:iconSave.documentId,requestId:iconSave.requestId,status:'snapshot',document,assets:[],readOnly:false});
   window.corionDashboard.setModsVisuals({shortcuts:[{id:'folder',kind:'icon',shape:'hexagon',assetId:null}]});
  },{iconSave});
  await page.locator('[data-folder-id="folder"] .shortcut-options').click();await page.getByRole('menuitem',{name:'Change folder icon',exact:true}).click();
  const modsIcon=await page.evaluate(()=>window.testMessages.filter(message=>message.type==='corion.shortcuts.folder.appearance.open').at(-1));
  assert.ok(modsIcon,'an existing Mods icon override opens its authoritative editor');assert.equal(JSON.parse(modsIcon.json).folderId,'folder');
  await reload();await page.evaluate(()=>window.corionModsEditor.selectItem('folder'));
  assert.equal(await page.locator('[data-folder-id="folder"]').evaluate(node=>node.classList.contains('mods-selected')),true,'folder selected for artwork editing');
  await page.evaluate(()=>window.corionModsEditor.close());
  assert.deepEqual(errors,[]);console.log('PASS: actual homepage all four corners for tiles/folders/clock/logo, ratio lock, numeric sizes, reset semantics, guides/Alt, keyboard controls, viewport fitting, save/close and narrow browser scales1/1.5/2 with reduced motion.');
 }finally{await browser.close();server.close();}
})().catch(error=>{console.error(error);server.close();process.exitCode=1;});
