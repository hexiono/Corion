((root) => {
  const clamp=(value,min,max)=>Math.min(Math.max(value,min),Math.max(min,max));
  const normalize=(id,rect,width,height)=>({id,x:width>rect.width?clamp(rect.x/(width-rect.width),0,1):0,y:height>rect.height?clamp(rect.y/(height-rect.height),0,1):0});
  const place=(point,rect,width,height)=>({x:point.x*Math.max(0,width-rect.width),y:point.y*Math.max(0,height-rect.height)});
  function moveGroup(rects,dx,dy,width,height) {
    if(!rects.length)return {x:0,y:0};
    const left=Math.min(...rects.map(r=>r.x)),top=Math.min(...rects.map(r=>r.y));
    const right=Math.max(...rects.map(r=>r.x+r.width)),bottom=Math.max(...rects.map(r=>r.y+r.height));
    return {x:clamp(dx,-left,width-right),y:clamp(dy,-top,height-bottom)};
  }
  function resize(start,corner,dx,dy,bounds,viewportWidth,viewportHeight,aspectLocked) {
    if(!['nw','ne','sw','se'].includes(corner))throw new Error('Choose a corner.');
    const west=corner.includes('w'),north=corner.includes('n');
    const ax=clamp(west?start.x+start.width:start.x,0,viewportWidth),ay=clamp(north?start.y+start.height:start.y,0,viewportHeight);
    const maxWidth=Math.max(0,Math.min(bounds.maxWidth,west?ax:viewportWidth-ax)),maxHeight=Math.max(0,Math.min(bounds.maxHeight,north?ay:viewportHeight-ay));
    let width=start.width+(west?-dx:dx),height=start.height+(north?-dy:dy);
    if(aspectLocked&&start.width>0&&start.height>0){
      const maxScale=Math.min(maxWidth/start.width,maxHeight/start.height),minScale=Math.min(maxScale,Math.max(bounds.minWidth/start.width,bounds.minHeight/start.height));
      const scale=clamp((width*start.width+height*start.height)/(start.width**2+start.height**2),minScale,maxScale);width=start.width*scale;height=start.height*scale;
    }else{width=clamp(width,Math.min(bounds.minWidth,maxWidth),maxWidth);height=clamp(height,Math.min(bounds.minHeight,maxHeight),maxHeight);}
    return {x:west?ax-width:ax,y:north?ay-height:ay,width,height};
  }
  function fitSize(size,width,height,aspectLocked) {
    if(!aspectLocked)return {width:Math.min(size.width,width),height:Math.min(size.height,height)};
    const scale=Math.max(0,Math.min(1,width/size.width,height/size.height));return {width:size.width*scale,height:size.height*scale};
  }
  function nearest(moving,center,targets) {
    const candidates=[];
    for(const target of targets)for(const [kind,point] of [['edge',moving],['center',center]])if(Math.abs(target-point)<=6)candidates.push({target,kind,distance:Math.abs(target-point)});
    candidates.sort((a,b)=>a.distance-b.distance||a.target-b.target||(a.kind==='edge'?-1:1));return candidates[0]||null;
  }
  function snapResize(rect,corner,neighbours,width,height,bypass=false,locked=false) {
    if(bypass)return {rect,vertical:null,horizontal:null};
    const xs=[width/2],ys=[height/2];
    for(const other of neighbours){xs.push(other.x,other.x+other.width/2,other.x+other.width);ys.push(other.y,other.y+other.height/2,other.y+other.height);}
    const west=corner.includes('w'),north=corner.includes('n'),ax=west?rect.x+rect.width:rect.x,ay=north?rect.y+rect.height:rect.y;
    let x=nearest(west?rect.x:rect.x+rect.width,rect.x+rect.width/2,xs),y=nearest(north?rect.y:rect.y+rect.height,rect.y+rect.height/2,ys);
    if(locked&&x&&y){if(x.distance<=y.distance)y=null;else x=null;}
    let w=x?Math.abs((x.kind==='center'?2*x.target-ax:x.target)-ax):rect.width;
    let h=y?Math.abs((y.kind==='center'?2*y.target-ay:y.target)-ay):rect.height;
    if(locked){if(x)h=w*rect.height/rect.width;else if(y)w=h*rect.width/rect.height;}
    if(w<=0||h<=0||w>(west?ax:width-ax)||h>(north?ay:height-ay))return {rect,vertical:null,horizontal:null};
    return {rect:{x:west?ax-w:ax,y:north?ay-h:ay,width:w,height:h},vertical:x?.target??null,horizontal:y?.target??null};
  }
  const api=Object.freeze({clamp,normalize,place,moveGroup,resize,fitSize,snapResize});
  if(typeof module==='object'&&module.exports)module.exports=api;else root.CorionCanvasLayout=api;
})(typeof window==='object'?window:globalThis);
