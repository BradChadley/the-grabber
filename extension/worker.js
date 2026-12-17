if(typeof importScripts==="function") importScripts("stream.js");
chrome.runtime.onInstalled.addListener(() => {
  chrome.contextMenus.removeAll(() => {
    chrome.contextMenus.create({id:"direct",title:"Save video with this browser…",contexts:["video","audio"]});
    chrome.contextMenus.create({id:"save",title:"Save video with this browser…",contexts:["link"],targetUrlPatterns:["*://*/*.m3u8*"]});
  });
});
async function saveMedia(info,tab) {
  if(!["save","direct"].includes(info.menuItemId)) return;
  let url;
  try {url=new URL(info.srcUrl || info.linkUrl)} catch {await chrome.action.setBadgeText({text:"!"});return}
  if (/\.(m3u8|mpd)$/i.test(url.pathname)) {
    if(tab?.id && /\.m3u8$/i.test(url.pathname) && (new URL(tab.url).origin===url.origin || url.protocol==="https:")) {
      try {
        await chrome.action.setBadgeText({text:"…"});
        const [{result}]=await chrome.scripting.executeScript({target:{tabId:tab.id},func:assembleStream,args:[url.href]});
        if(!result?.blob?.startsWith("blob:"+new URL(tab.url).origin+"/") || !["mp4","ts"].includes(result.ext)) throw Error("Unsupported stream");
        const name=decodeURIComponent(url.pathname.split("/").pop()).replace(/\.m3u8$/i,"").replace(/[^a-z0-9_-]/gi,"_").slice(0,90)||"video";
        const id=await chrome.downloads.download({url:result.blob,filename:name+"."+result.ext,conflictAction:"uniquify"});
        await chrome.action.setBadgeText({text:""});
        return id;
      } catch { /* Leave unsupported streams to the desktop engine. */ }
    }
    await chrome.action.setBadgeText({text:"APP"});
    return;
  }
  if(info.linkUrl && !info.srcUrl) return;
  if(!["http:","https:"].includes(url.protocol) || url.username || url.password) {
    await chrome.action.setBadgeText({text:"!"});
    return;
  }
  try {
    const id = await chrome.downloads.download({url:url.href});
    await chrome.action.setBadgeText({text:""});
    return id;
  } catch {
    await chrome.action.setBadgeText({text:"!"});
  }
}
chrome.contextMenus.onClicked.addListener(saveMedia);

// Resolve only a single media source on an explicit popup click.
async function fromPopup(tabId){
 const tab=await chrome.tabs.get(tabId);
 if(!tab.active || !/^https?:/.test(tab.url)) return {ok:false};
 const [{result}]=await chrome.scripting.executeScript({target:{tabId},func:()=>{
   const players=[...document.querySelectorAll("video,audio")];
   if(!players.length) return [];
   function playlists(urls){
     return [...new Set(urls.filter(path=>{
       try{const u=new URL(path);return (u.origin===location.origin || u.protocol==="https:") && /\.m3u8$/i.test(u.pathname) && !u.username && !u.password;}catch{return false;}
     }))];
   }
   // Prefer the actual selected player source to unrelated resource entries.
   const active=[...new Set(players.map(p=>p.currentSrc||p.src).filter(Boolean))];
   if(active.length===1){
     const media=new URL(active[0],location.href);
     if((media.origin===location.origin || media.protocol==="https:") &&
        !media.username && !media.password && /\.(mp4|webm|mov|mp3|m4a|ogg|wav|m4v|flac|opus|aac)$/i.test(media.pathname))return [media.href];
   }
   const direct=playlists(players.flatMap(p=>[p.currentSrc,p.src,...[...p.querySelectorAll("source")].map(s=>s.src)]));
   if(direct.length) return direct;
   return playlists(performance.getEntriesByType("resource").map(r=>r.name));
 }});
 if(result?.length!==1) return {ok:false,reason:result?.length?"Several playlists found. Right-click a specific playlist link.":"No single supported video found. Try sending the page instead."};
 const playlist=/\.m3u8$/i.test(new URL(result[0]).pathname);
 const id=await saveMedia(playlist?{menuItemId:"save",linkUrl:result[0]}:{menuItemId:"direct",srcUrl:result[0]},tab);
 return {ok:Number.isInteger(id)};
}
chrome.runtime.onMessage?.addListener((msg,sender,reply)=>{
 if(sender.url!==chrome.runtime.getURL("popup.html") || !Number.isInteger(msg?.streamTab))return;
 fromPopup(msg.streamTab).then(reply,()=>reply({ok:false}));
 return true;
});

// Only report downloads started through this extension. No access to browser
// credentials or to the contents of the downloaded file is needed.
async function finished(delta) {
 if (delta.state?.current !== "complete") return;
 const [item]=await chrome.downloads.search({id:delta.id});
 if (!item || item.byExtensionId !== chrome.runtime.id || item.state!=="complete") return;
 if (!/\.(mp4|m4v|mkv|webm|mp3|wav|m4a|mov|ogg|flac|opus|aac|avi|ts)$/i.test(item.filename)) return;
 try {
   const response=await chrome.runtime.sendNativeMessage("app.thegrabber.rust",{path:item.filename,bytes:item.fileSize});
   if(!response?.ok) throw Error("History unavailable");
   await chrome.action.setBadgeText({text:""});
 } catch {await chrome.action.setBadgeText({text:"!"});}
}
chrome.downloads.onChanged.addListener(finished);
