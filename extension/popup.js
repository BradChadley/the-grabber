const check=document.querySelector("#check");
check.onclick=async()=>{
 const status=document.querySelector("#status");
 check.disabled=true;
 status.textContent="Checking…";
 try {
  const reply=await chrome.runtime.sendNativeMessage("app.thegrabber.rust",{check:true});
  if(!reply?.ok) throw new Error();
  status.textContent="Connected to The Grabber.";
 } catch {
  status.textContent="Open The Grabber → Settings → Browser → Extension → Setup. Run Set up, then reload this extension.";
 } finally { check.disabled=false; }
};
const stream=document.querySelector("#stream");
stream.onclick=async()=>{
 const status=document.querySelector("#progress");
 stream.disabled=true;
 status.textContent="Checking this tab…";
 try{
  const [tab]=await chrome.tabs.query({active:true,currentWindow:true});
  const result=await chrome.runtime.sendMessage({streamTab:tab.id});
  status.textContent=result?.ok?"Saving in browser.":result?.reason||"Send the page to The Grabber to try the desktop downloader.";
 } catch{status.textContent="Open a video page first.";}
 finally{stream.disabled=false;}
};
chrome.tabs.query({active:true,currentWindow:true}).then(([tab]) => {
 if(!tab || !/^https?:\/\//.test(tab.url)) return;
 const url = new URL(tab.url);
 if(url.username || url.password || url.href.length>4096) return;
 document.querySelector("#site").textContent = url.hostname;
 document.querySelector("#send").href = "grabber-rust:" + encodeURIComponent(url.href);
});
