let pending
export function loadYouTubeApi(){
 if(window.YT?.Player)return Promise.resolve(window.YT)
 if(pending)return pending
 pending=new Promise((resolve,reject)=>{
  const previous=window.onYouTubeIframeAPIReady,script=document.createElement('script');let finished=false
  const cleanup=()=>{clearTimeout(timeout);script.onerror=null;if(window.onYouTubeIframeAPIReady===ready)window.onYouTubeIframeAPIReady=previous}
  const fail=()=>{if(finished)return;finished=true;cleanup();script.remove();reject(new Error('YouTube player script could not load. Check your connection and retry.'))}
  const ready=()=>{if(finished)return;if(!window.YT?.Player){fail();return}finished=true;cleanup();if(typeof previous==='function'){try{previous()}catch{}}resolve(window.YT)}
  const timeout=setTimeout(fail,30000);window.onYouTubeIframeAPIReady=ready;script.src='https://www.youtube.com/iframe_api';script.async=true;script.referrerPolicy='strict-origin-when-cross-origin';script.onerror=fail;document.head.appendChild(script)
 }).catch(error=>{pending=null;throw error})
 return pending
}
