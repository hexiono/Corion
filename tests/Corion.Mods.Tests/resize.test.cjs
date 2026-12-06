const test=require('node:test');const assert=require('node:assert/strict');
const math=require('../../src/Corion.Shell/Pages/mods-layout.js');
test('all four corners hold the opposite anchor and preserve locked ratio',()=>{
 const original={x:100,y:80,width:100,height:60};
 for(const corner of ['nw','ne','sw','se']){
  const result=math.resize(original,corner,corner.includes('w')?-40:40,corner.includes('n')?-24:24,{minWidth:48,minHeight:48,maxWidth:360,maxHeight:240},800,600,true);
  assert.ok(Math.abs(result.width/result.height-100/60)<.00001);
  assert.equal(corner.includes('w')?result.x+result.width:result.x,corner.includes('w')?200:100);
  assert.equal(corner.includes('n')?result.y+result.height:result.y,corner.includes('n')?140:80);
 }
});
test('unlocked resize honors independent dimensions and viewport bounds',()=>{
 const result=math.resize({x:10,y:20,width:90,height:90},'se',1000,1000,{minWidth:48,minHeight:48,maxWidth:360,maxHeight:240},200,150,false);
 assert.deepEqual(result,{x:10,y:20,width:190,height:130});
 const small=math.resize({x:0,y:0,width:48,height:48},'nw',100,100,{minWidth:48,minHeight:48,maxWidth:360,maxHeight:240},30,30,false);
 assert.ok(small.x>=0&&small.y>=0&&small.x+small.width<=30&&small.y+small.height<=30);
});
test('guides choose the nearest deterministic candidate within six pixels and Alt bypasses',()=>{
 const rect={x:20,y:20,width:80,height:60};const neighbours=[{id:'far',x:104,y:180,width:20,height:20},{id:'near',x:102,y:240,width:20,height:20}];
 const result=math.snapResize(rect,'se',neighbours,500,400,false);
 assert.equal(result.rect.width,82);assert.equal(result.vertical,102);assert.equal(result.horizontal,null);
 assert.deepEqual(math.snapResize(rect,'se',neighbours,500,400,true),{rect,vertical:null,horizontal:null});
 assert.equal(math.snapResize({x:0,y:0,width:243,height:70},'se',[],500,400,false).vertical,null);
 assert.equal(math.snapResize({x:0,y:0,width:245,height:70},'se',[],500,400,false).vertical,250);
});
test('rendering a saved size in a small viewport leaves the intended size untouched',()=>{
 const saved={width:320,height:240};const result=math.fitSize(saved,180,120,true);
 assert.deepEqual(saved,{width:320,height:240});assert.deepEqual(result,{width:160,height:120});
});
