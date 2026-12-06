using System.Text.Json;

namespace Corion.Shell;

/// <summary>All controls target the original document lease, never another player or login context.</summary>
internal static class MusicPlaybackScripts
{
    // Suppress only the source presentation after a capturable frame exists. Playback remains original.
    // Compositor-only capture must keep its original surface visible; never cover what it captures.
    private const string SourcePresentation = """
        const restoreSourcePicture=()=>{
          const p=s.sourcePicture;if(!p)return;
          if(p.video.style.getPropertyValue('opacity')==='0'&&p.video.style.getPropertyPriority('opacity')==='important'){
            if(p.value)p.video.style.setProperty('opacity',p.value,p.priority);else p.video.style.removeProperty('opacity');
          }
          p.mask.remove();p.observer?.disconnect();
          const layer=registry.sourceLayers?.get(p.container);
          if(layer&&--layer.count===0){
            if(p.container.style.getPropertyValue('isolation')==='isolate'&&p.container.style.getPropertyPriority('isolation')==='important'){
              if(layer.value)p.container.style.setProperty('isolation',layer.value,layer.priority);else p.container.style.removeProperty('isolation');
            }
            registry.sourceLayers.delete(p.container);
          }
          window.removeEventListener('resize',p.place);window.removeEventListener('scroll',p.place,true);
          delete s.sourcePicture;
        };
        const suppressSourcePicture=()=>{
          if(s.provider!=='youtube'||s.kind!=='video'||!m||!document.body)return;
          if(s.sourcePicture?.video===m){s.sourcePicture.place();return;}
          restoreSourcePicture();
          const mask=document.createElement('div');mask.dataset.corionSourcePlaceholder=s.id;
          mask.setAttribute('role','note');mask.textContent='Playing in Corion pop-out';
          // Stay in the media layer: player controls, captions and page overlays remain above it.
          const container=m.closest('.html5-video-container')||m.parentElement;if(!container)return;
          const layers=registry.sourceLayers||(registry.sourceLayers=new Map());let layer=layers.get(container);
          if(!layer){layer={count:0,value:container.style.getPropertyValue('isolation'),priority:container.style.getPropertyPriority('isolation')};
            layers.set(container,layer);container.style.setProperty('isolation','isolate','important');}layer.count++;
          mask.style.cssText='position:absolute!important;background:#000!important;color:#b9b1a6!important;font:13px system-ui!important;align-items:center!important;justify-content:center!important;pointer-events:none!important;z-index:0!important;box-sizing:border-box!important;';
          const p={video:m,mask,container,value:m.style.getPropertyValue('opacity'),priority:m.style.getPropertyPriority('opacity')};
          p.place=()=>{const r=p.video.getBoundingClientRect(),parent=mask.offsetParent,base=parent?.getBoundingClientRect();
            mask.style.setProperty('display',p.video.isConnected&&r.width>0&&r.height>0?'flex':'none','important');
            const left=r.left-(base?.left||0)+(parent?parent.scrollLeft:window.scrollX)-(parent?.clientLeft||0);
            const top=r.top-(base?.top||0)+(parent?parent.scrollTop:window.scrollY)-(parent?.clientTop||0);
            for(const [key,value] of Object.entries({left,top,width:r.width,height:r.height}))mask.style.setProperty(key,value+'px','important');};
          container.append(mask);s.sourcePicture=p;m.style.setProperty('opacity','0','important');p.place();
          window.addEventListener('resize',p.place,{passive:true});window.addEventListener('scroll',p.place,{passive:true,capture:true});
          if(typeof ResizeObserver==='function'){p.observer=new ResizeObserver(p.place);p.observer.observe(m);}
        };
        """;
    private const string Selection = "const media=[...document.querySelectorAll('video,audio')].filter(m=>m.isConnected&&m.readyState>=2).sort((a,b)=>Number(a.paused)-Number(b.paused));";
    private const string Controls = """
        const usable=b=>!!b&&!b.disabled&&b.getAttribute('aria-disabled')!=='true'&&b.getClientRects().length>0;
        const buttons=[...document.querySelectorAll('button,[role="button"]')].slice(0,500);
        const named=(pattern)=>buttons.find(b=>usable(b)&&pattern.test((b.getAttribute('aria-label')||b.getAttribute('title')||'').trim()));
        const exact=selector=>{const b=document.querySelector(selector);return usable(b)?b:null;};
        const controls={
          toggle:(s.provider==='spotify'?exact('[data-testid="control-button-playpause"]'):null)||named(/^(play|pause|resume)( (song|track|music|playback))?$|^play\s*\/\s*pause$/i),
          previous:(s.provider==='spotify'?exact('[data-testid="control-button-skip-back"]'):s.provider==='youtube'?exact('.ytp-prev-button'):null)||named(/^(previous (track|song)|skip back)$/i)||(s.provider!=='custom'?named(/^(previous|backward)$/i):null),
          next:(s.provider==='spotify'?exact('[data-testid="control-button-skip-forward"]'):s.provider==='youtube'?exact('.ytp-next-button'):null)||named(/^(next (track|song|video)|skip forward)$/i)||(s.provider!=='custom'?named(/^(next|forward)$/i):null),
          repeat:(s.provider==='spotify'?exact('[data-testid="control-button-repeat"]'):null)||named(/^(repeat( (off|on|one|track|song|all))?|(enable|disable|turn on|turn off) repeat)$/i)
        };
        const handler=action=>typeof registry.handlers?.[action]==='function'?registry.handlers[action]:null;
        const action=(button,sessionAction)=>!!button||!!handler(sessionAction);
        """;

    private static string Reference(string lease) =>
        "const registry=window.__corionFloatingPlayers;const s=registry?.leases[" + JsonSerializer.Serialize(lease) +
        "];if(!s)return JSON.stringify({exists:false,error:'This playback source has retired.'});let m=s.media?.isConnected?s.media:null;" +
        // Spotify replaces its hidden audio node when changing tracks. Rebind only its audio lease,
        // within this original document; video leases and arbitrary pages keep exact element identity.
        "if(!m&&s.kind==='audio'&&s.provider==='spotify'){const candidates=[...document.querySelectorAll('video,audio')].filter(x=>x.isConnected&&x.readyState>=2);if(candidates.length===1){m=candidates[0];s.media=m;}}";

    internal static string Attach(string lease, string provider, bool audioOnly = false) => "(async()=>{" + Selection +
        "const audioOnly=" + (audioOnly ? "true" : "false") + ";const registry=window.__corionFloatingPlayers||{leases:Object.create(null),handlers:{}};" +
        "const candidates=audioOnly?media:media.filter(m=>m.tagName==='VIDEO'&&m.videoWidth>0);" +
        "const used=m=>Object.values(registry.leases).find(s=>s.media===m&&s.kind===(audioOnly?'audio':m.tagName==='VIDEO'&&m.videoWidth>0?'video':'audio'));" +
        "const m=candidates.find(m=>!used(m))||candidates[0]||media[0]||null;const existing=m?used(m):Object.values(registry.leases).find(s=>s.kind==='audio');" +
        "if(existing)return JSON.stringify({existingLease:existing.id,kind:existing.kind});" +
        "const s={id:" + JsonSerializer.Serialize(lease) + ",provider:" + JsonSerializer.Serialize(provider) + ",media:m,viewportWidth:innerWidth,viewportHeight:innerHeight,kind:!audioOnly&&m?.tagName==='VIDEO'&&m.videoWidth>0?'video':'audio'};" + Controls + """
        if(!m&&!controls.toggle)return JSON.stringify({error:'Start playback in the original music tab first. This website does not expose supported playback controls.'});
        if(s.kind==='video'&&m.mediaKeys)return JSON.stringify({error:'This protected video cannot be displayed in a Corion floating window. Use its original source tab.'});
        window.__corionFloatingPlayers=registry;registry.leases[s.id]=s;
        const session=navigator.mediaSession;
        if(!registry.session&&session&&typeof session.setActionHandler==='function'){
          registry.session=session;registry.originalSetActionHandler=session.setActionHandler;
          registry.actionBridge=function(action,callback){const result=registry.originalSetActionHandler.call(this,action,callback);if(window.__corionFloatingPlayers===registry)registry.handlers[action]=callback;return result;};
          try{session.setActionHandler=registry.actionBridge;}catch{}
        }
        return JSON.stringify({kind:s.kind});
        })()
        """;

    internal static string Poll(string lease) => "(()=>{" + Reference(lease) + Controls + """
        const metadata=navigator.mediaSession?.metadata;
        const paused=m?m.paused:navigator.mediaSession?.playbackState==='playing'?false:!!controls.toggle&&/^play|^resume/i.test(controls.toggle.getAttribute('aria-label')||controls.toggle.getAttribute('title')||'');
        const cover=s.provider==='spotify'?document.querySelector('[data-testid="now-playing-widget"] img,[data-testid="cover-art-image"]'):
          s.provider==='apple'?document.querySelector('.web-chrome-playback-lcd__artwork img,.web-chrome-playback-controls__artwork img'):document.querySelector('[data-corion-artwork],[data-player-artwork]');
        const raw=metadata?.artwork?.find(a=>a.src)?.src||cover?.currentSrc||cover?.src||'';
        let artwork='';try{artwork=raw?new URL(raw,location.href).href:'';}catch{}
        return JSON.stringify({exists:!!m||s.kind==='audio'&&!!controls.toggle,paused,
          title:(metadata?.title||document.title||'Your source tab').slice(0,256),artist:(metadata?.artist||'').slice(0,256),artwork:artwork.slice(0,4096),
          canToggle:!!m||action(controls.toggle,paused?'play':'pause'),canStop:!!m||!!handler('stop'),
          canPrevious:action(controls.previous,'previoustrack'),canNext:action(controls.next,'nexttrack'),canRepeat:!!m||!!controls.repeat,
          repeating:controls.repeat?controls.repeat.getAttribute('aria-pressed')==='true'||controls.repeat.getAttribute('aria-checked')==='true':!!m?.loop,
          canVolume:!!m,volume:m?.volume??1,muted:!!m?.muted});
        })()
        """;

    internal static string Command(string lease, MusicPlaybackAction action, double? volume = null) => "(async()=>{" + Reference(lease) + Controls +
        "const volume=" + JsonSerializer.Serialize(double.IsFinite(volume ?? double.NaN) ? Math.Clamp(volume!.Value, 0, 1) : (double?)null) + ";const requested=" + JsonSerializer.Serialize(action.ToString().ToLowerInvariant()) + ";" + """
        const invoke=(button,name)=>{if(button){button.click();return true;}const callback=handler(name);if(callback){callback({action:name});return true;}return false;};
        let applied=false;
        switch(requested){
          case 'toggle':
            if(s.kind==='video'&&m){if(m.paused)await m.play();else m.pause();applied=true;}
            else if(controls.toggle)applied=invoke(controls.toggle,'play');
            else if(m){if(m.paused)await m.play();else m.pause();applied=true;}
            else applied=invoke(null,navigator.mediaSession?.playbackState==='playing'?'pause':'play');break;
          case 'stop':if(m){m.pause();if(Number.isFinite(m.duration)&&m.seekable?.length)m.currentTime=m.seekable.start(0);applied=true;}else applied=invoke(null,'stop');break;
          case 'previous':applied=invoke(controls.previous,'previoustrack');break;
          case 'next':applied=invoke(controls.next,'nexttrack');break;
          case 'repeat':if(controls.repeat){controls.repeat.click();applied=true;}else if(m){m.loop=!m.loop;applied=true;}break;
          case 'volume':if(m&&volume!==null){m.volume=volume;if(volume>0)m.muted=false;applied=true;}break;
          case 'togglemute':if(m){m.muted=!m.muted;applied=true;}break;
        }
        return JSON.stringify({exists:true,applied,error:applied?'':'This website does not expose that playback control.'});
        })()
        """;

    internal static string Retire(string lease) => "(async()=>{" + Reference(lease) + SourcePresentation + """
        restoreSourcePicture();
        if(s.canvas){s.canvas.width=s.canvas.height=0;s.canvas=null;}
        delete registry.leases[s.id];
        if(Object.keys(registry.leases).length===0){
          if(registry.session?.setActionHandler===registry.actionBridge)registry.session.setActionHandler=registry.originalSetActionHandler;
          if(window.__corionFloatingPlayers===registry)delete window.__corionFloatingPlayers;
        }
        return '{}';})()
        """;

    internal static string Frame(string lease) => "(()=>{" + Reference(lease) + SourcePresentation + """
        if(!m||m.tagName!=='VIDEO'){restoreSourcePicture();return JSON.stringify({exists:false});}
        if(m.mediaKeys){restoreSourcePicture();return JSON.stringify({exists:true,unsupported:'Protected video cannot be captured. Use the source tab.'});}
        const maximumWidth=960,maximumHeight=540;
        if(!s.surfaceCapture){
          try{
            const canvas=s.canvas||(s.canvas=document.createElement('canvas'));
            const scale=Math.min(1,maximumWidth/m.videoWidth,maximumHeight/m.videoHeight);
            if(!(scale>0))return JSON.stringify({exists:true,waiting:true});
            const width=Math.max(1,Math.round(m.videoWidth*scale)),height=Math.max(1,Math.round(m.videoHeight*scale));
            if(canvas.width!==width||canvas.height!==height){canvas.width=width;canvas.height=height;}
            canvas.getContext('2d',{alpha:false}).drawImage(m,0,0,width,height);
            const data=canvas.toDataURL('image/jpeg',.72);suppressSourcePicture();
            return JSON.stringify({exists:true,data,time:m.currentTime,sourceSuppressed:!!s.sourcePicture});
          }catch(error){s.surfaceCapture=true;if(s.canvas){s.canvas.width=s.canvas.height=0;s.canvas=null;}}
        }
        restoreSourcePicture();
        const bounds=m.getBoundingClientRect();
        if(bounds.width<=0||bounds.height<=0)return JSON.stringify({exists:true,needsViewport:true,width:s.viewportWidth,height:s.viewportHeight});
        if(innerWidth>0&&innerHeight>0){s.viewportWidth=innerWidth;s.viewportHeight=innerHeight;}
        const x=Math.max(0,bounds.left+scrollX),y=Math.max(0,bounds.top+scrollY);
        return JSON.stringify({exists:true,surface:true,x,y,width:Math.min(bounds.width,8192),height:Math.min(bounds.height,8192),time:m.currentTime});
        })()
        """;
}
