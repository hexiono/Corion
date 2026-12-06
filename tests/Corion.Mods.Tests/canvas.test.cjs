const assert=require('node:assert/strict');
const fs=require('node:fs');
const path=require('node:path');
const http=require('node:http');
const {chromium}=require(path.resolve('.tools/mods-ui-check/node_modules/playwright-core'));
const root=process.cwd();
const preferences=JSON.parse(fs.readFileSync('obj/mods-check/preferences.json','utf8'));
const math=require('../../src/Corion.Shell/Pages/mods-layout.js');
assert.deepEqual(math.moveGroup([{x:20,y:10,width:50,height:50},{x:90,y:30,width:50,height:50}],1000,-1000,200,150),{x:60,y:-10});
const server=http.createServer((req,res)=>{
  const url=new URL(req.url,'http://localhost');
  const target=path.resolve(root,url.pathname.startsWith('/Pages/')?'src/Corion.Shell'+url.pathname:'.'+url.pathname);
  if(!target.startsWith(root+path.sep)){res.writeHead(403);return res.end();}
  fs.readFile(target,(error,content)=>{if(error){res.writeHead(404);return res.end();}
    const ext=path.extname(target);res.setHeader('Content-Type',({'.html':'text/html','.js':'text/javascript','.css':'text/css','.png':'image/png','.jpg':'image/jpeg'})[ext]||'application/octet-stream');res.end(content);});
});
(async()=>{
  await new Promise(resolve=>server.listen(0,'127.0.0.1',resolve));
  const browser=await chromium.launch({headless:true,executablePath:'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',args:['--no-first-run']});
  try{
    const page=await browser.newPage({viewport:{width:1200,height:800}});
    const errors=[];page.on('pageerror',error=>errors.push(error.message));
    await page.addInitScript(()=>{window.testMessages=[];window.CefSharp={PostMessage:value=>window.testMessages.push(value)};});
    await page.goto('http://127.0.0.1:'+server.address().port+'/Pages/start.html');
    const documentId=await page.evaluate(()=>window.corionPresentation.documentId);
    const shortcuts={schemaVersion:1,revision:1,decks:[{id:'default',name:'Quick links'}],selectedDeck:'default',
      links:[{id:'first',name:'First',url:'https://example.com',deckId:'default',appearance:{kind:'icon',assetId:null,focalX:.5,focalY:.5,zoom:1,playback:'automatic',repeat:true}},
        {id:'second',name:'Second',url:'https://example.org',deckId:'default',appearance:{kind:'icon',assetId:null,focalX:.5,focalY:.5,zoom:1,playback:'automatic',repeat:true}}]};
    await page.evaluate(({documentId,shortcuts,preferences})=>{
      window.corionDashboard.receiveShortcutMedia({documentId,requestId:'test',status:'snapshot',document:shortcuts,assets:[],readOnly:false});
      window.corionDashboard.setActive(true);
      window.corionModsEditor.receive({documentId,token:'test-token',preferences,shortcuts,assets:[],icons:[],busy:false,dirty:false});
    },{documentId,shortcuts,preferences});
    await page.waitForSelector('.mods-inspector');
    assert.equal(await page.locator('[data-mods-id="clock"]').count(),1,'actual clock is movable');
    assert.equal(await page.locator('[data-mods-id="hero"]').count(),1,'actual branding/search is movable');
    const clean=await page.evaluate(()=>JSON.parse(window.corionModsEditor.snapshot()));
    assert.deepEqual(clean.customization.positions,[],'opening editor alone is clean');
    await page.evaluate(()=>{
      // The inspector has several color pickers; target the UI accent control by name.
      const color=document.querySelector('.mods-inspector input[type="color"][aria-label="UI accent"]');
      color.value='#12AB34';color.dispatchEvent(new Event('input',{bubbles:true}));
    });
    await page.evaluate(({documentId,shortcuts,preferences})=>window.corionModsEditor.receive({
      documentId,token:'test-token',preferences,shortcuts,assets:[],icons:[],busy:false,dirty:false,clientRevision:0
    }),{documentId,shortcuts,preferences});
    assert.equal(await page.evaluate(()=>JSON.parse(window.corionModsEditor.snapshot()).uiAccentColor),'#12AB34',
      'same-session native snapshot preserves a locally pending edit');
    await page.waitForTimeout(150);
    assert(await page.evaluate(()=>window.testMessages.some(m=>m.action==='update'&&JSON.parse(m.json).uiAccentColor==='#12AB34')),
      'pending edit still flushes after a native snapshot');
    const bounds=await page.locator('[data-shortcut-id="first"]').boundingBox();
    await page.mouse.move(bounds.x+12,bounds.y+12);await page.mouse.down();await page.mouse.move(bounds.x+116,bounds.y+92,{steps:5});await page.mouse.up();
    const moved=await page.evaluate(()=>JSON.parse(window.corionModsEditor.snapshot()));
    assert(moved.customization.positions.find(p=>p.id==='first').x>0);
    assert(await page.evaluate(()=>window.testMessages.some(m=>m.action==='update')),'drag submits an update');
    await page.getByRole('button',{name:'Select all shortcuts',exact:true}).click();
    const first=await page.locator('[data-shortcut-id="first"]').boundingBox(),second=await page.locator('[data-shortcut-id="second"]').boundingBox();
    await page.mouse.move(first.x+10,first.y+10);await page.mouse.down();await page.mouse.move(first.x+50,first.y+42,{steps:4});await page.mouse.up();
    const a=await page.locator('[data-shortcut-id="first"]').boundingBox(),b=await page.locator('[data-shortcut-id="second"]').boundingBox();
    assert(Math.abs((a.x-first.x)-(b.x-second.x))<1,'group shares x translation');
    assert(Math.abs((a.y-first.y)-(b.y-second.y))<1,'group shares y translation');
    await page.locator('.mods-shapes [data-shape="star"]').click();
    assert.equal(await page.locator('[data-shortcut-id="first"]').getAttribute('data-mods-shape'),'star');
    await page.locator('.mods-shapes [data-shape="rectangle"]').click();
    const rectangle=await page.locator('[data-shortcut-id="first"] .shortcut-tile').boundingBox();
    assert(Math.abs(rectangle.width/rectangle.height-1.5)<.03,'rectangle is 3:2');
    await page.getByRole('combobox',{name:'Tile size',exact:true}).selectOption('large');await page.waitForTimeout(150);
    await page.setViewportSize({width:720,height:480});
    const resized=await page.locator('[data-shortcut-id="first"]').boundingBox();
    assert(resized.x>=0&&resized.x+resized.width<=721,'resize keeps tile reachable');
    await page.getByRole('button',{name:'Save',exact:true}).click();
    assert(await page.evaluate(()=>window.testMessages.some(m=>m.action==='save')),'Save sends native commit intent');
    await page.evaluate(({documentId,shortcuts})=>{
      const last=window.testMessages.filter(m=>m.action==='update').at(-1);
      window.corionModsEditor.receive({documentId,token:'test-token',preferences:JSON.parse(last.json),shortcuts,
        assets:[],icons:[],busy:true,saving:true,clientRevision:last.clientRevision,dirty:true});
    },{documentId,shortcuts});
    assert(await page.getByRole('button',{name:'Cancel',exact:true}).isDisabled(),'Cancel is disabled during commit');
    await page.evaluate(({documentId,shortcuts,preferences})=>window.corionModsEditor.receive({
      documentId,token:'test-token',preferences,shortcuts,assets:[],icons:[],busy:false,saving:false,
      clientRevision:0,replaceDraft:true,dirty:false,message:'Saved design reloaded.'
    }),{documentId,shortcuts,preferences});
    assert.equal(await page.evaluate(()=>JSON.parse(window.corionModsEditor.snapshot()).uiAccentColor),preferences.uiAccentColor,
      'explicit Reload may replace a draft');
    assert(await page.getByRole('button',{name:'Cancel',exact:true}).isEnabled());
    await page.screenshot({path:'obj/mods-check/canvas-editor.png',fullPage:true});
    await page.evaluate(()=>window.corionModsEditor.close());
    assert.equal(await page.locator('.mods-inspector').count(),0);
    assert.equal(await page.locator('[data-mods-id]').count(),0);
    await page.evaluate(()=>{
      window.corionModsEditor.applySaved({configuration:null,assets:[]});
      window.dispatchEvent(new Event('resize'));
    });
    assert.equal(await page.locator('.shortcut[data-mods-shape]').count(),0,'legacy profiles keep their existing shape on resize');
    assert.deepEqual(errors,[],'no page exceptions');
    const settings=await browser.newPage();const settingsErrors=[];settings.on('pageerror',e=>settingsErrors.push(e.message));
    await settings.goto('http://127.0.0.1:'+server.address().port+'/Pages/settings.html');
    assert.equal(await settings.locator('#quickbarPosition').count(),0,'old positional picker removed');
    assert.deepEqual(settingsErrors,[],'settings still initializes');
    console.log('PASS: actual homepage, clean entry, individual/group drag, shapes, resize, pending snapshot retention, Save/Cancel states, Reload and Settings initialization.');
    await page.screenshot({path:'obj/mods-check/canvas.png',fullPage:true});
  }finally{await browser.close();server.close();}
})().catch(error=>{console.error(error);server.close();process.exitCode=1;});
