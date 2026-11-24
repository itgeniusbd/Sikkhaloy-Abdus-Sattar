import{useEffect,useRef,useState}from'react'
import{loadYouTubeApi}from'../lib/youtubePlayer.js'
import{useLang}from'../context/LanguageContext.jsx'
export default function YouTubeSlide({videoId,title,onHold,stopRef}){
 const{lang}=useLang(),host=useRef(null),playerRef=useRef(null),callback=useRef(onHold),started=useRef(false),intent=useRef(false),watchdog=useRef(null)
 const[playerState,setPlayerState]=useState(-1)
 const[ready,setReady]=useState(false),[played,setPlayed]=useState(false),[error,setError]=useState(null),[retry,setRetry]=useState(0),[blocked,setBlocked]=useState(false)
 callback.current=onHold;const text=(bn,en)=>lang==='bn'?bn:en
 function hold(value){callback.current(value)}
 function startIntent(){if(!playerRef.current||!ready)return;intent.current=true;hold(true);clearTimeout(watchdog.current);watchdog.current=setTimeout(()=>{if(!started.current){intent.current=false;hold(false);setBlocked(true)}},5000)}
 function play(){if(!ready||!playerRef.current)return;startIntent();setPlayed(true);setBlocked(false);try{playerRef.current.playVideo()}catch{intent.current=false;clearTimeout(watchdog.current);hold(false);setPlayed(false);setError({kind:'command'})}}
 useEffect(()=>{
  let active=true,player;started.current=false;intent.current=false;setReady(false);setPlayed(false);setPlayerState(-1);setError(null);setBlocked(false)
  const frame=document.createElement('iframe');frame.title=title||'Academy video';frame.src='https://www.youtube-nocookie.com/embed/'+videoId+'?autoplay=0&playsinline=1&rel=0&enablejsapi=1&origin='+encodeURIComponent(window.location.origin);frame.allow='autoplay; encrypted-media; picture-in-picture; fullscreen';frame.allowFullscreen=true;frame.referrerPolicy='strict-origin-when-cross-origin';host.current.appendChild(frame)
  const stop=()=>{clearTimeout(watchdog.current);intent.current=false;started.current=false;try{player?.stopVideo?.()}catch{}};stopRef.current=stop
  function failed(value){if(!active)return;stop();setPlayed(false);setReady(false);setError(value);hold(false)}
  loadYouTubeApi().then(YT=>{
   if(!active)return
   player=new YT.Player(frame,{events:{onReady:()=>{if(active){setReady(true)}},onStateChange:event=>{
    if(!active)return
    setPlayerState(event.data)
    if(event.data===1||(event.data===3&&(intent.current||started.current))){started.current=true;intent.current=false;clearTimeout(watchdog.current);setPlayed(true);setBlocked(false);hold(true)}
    else if(event.data===2&&(started.current||intent.current)){started.current=true;intent.current=false;clearTimeout(watchdog.current);setPlayed(true);hold(true)}
    else if(event.data===0){started.current=false;intent.current=false;clearTimeout(watchdog.current);setPlayed(false);setBlocked(false);hold(false)}
   },onError:event=>failed({kind:'youtube',code:Number(event.data)||'unknown'}),onAutoplayBlocked:()=>{if(!active)return;clearTimeout(watchdog.current);intent.current=false;if(!started.current)hold(false);setPlayed(true);setBlocked(true)}}});playerRef.current=player
  }).catch(()=>failed({kind:'script'}))
  return()=>{active=false;stop();try{player?.destroy?.()}catch{};playerRef.current=null;if(stopRef.current===stop)stopRef.current=null;host.current?.replaceChildren()}
 },[videoId,stopRef,retry])
 useEffect(()=>{const frame=host.current?.querySelector('iframe');if(frame)frame.title=title||'Academy video'},[title])
 let message='';if(error){if(error.kind==='youtube'){const descriptions={2:text('ভিডিও লিংকটি সঠিক নয়','Invalid video parameter'),5:text('ব্রাউজারে ভিডিও চালু হয়নি','Browser player could not play this video'),100:text('ভিডিওটি সরানো হয়েছে অথবা ব্যক্তিগত','Video removed or private'),101:text('ভিডিও মালিক ওয়েবসাইটে দেখানোর অনুমতি দেননি','Video owner disabled embedding'),150:text('ভিডিও মালিক ওয়েবসাইটে দেখানোর অনুমতি দেননি','Video owner disabled embedding'),153:text('YouTube ওয়েবসাইটের পরিচয় পায়নি; browser referrer পরীক্ষা করুন','YouTube did not receive website identification; check browser referrer')};message=(descriptions[error.code]||text('YouTube প্লেয়ার ত্রুটি','YouTube player error'))+' ('+error.code+')'}else message=text('প্লেয়ার লোড হয়নি। সংযোগ পরীক্ষা করে আবার চেষ্টা করুন।','Player could not load. Check your connection and retry.')}
 return <div className="academy-video-screen" data-playback-started={played} data-youtube-state={playerState} data-youtube-error={error?.code||error?.kind||undefined}><div className="academy-player-host" ref={host}/>{!played&&<img className="academy-video-poster" src={'https://i.ytimg.com/vi/'+videoId+'/hqdefault.jpg'} alt="" aria-hidden="true" onError={e=>{e.currentTarget.style.visibility='hidden'}}/>}{!played&&<div className="academy-video-cover">{error?<><p role="status">{message}</p><div className="video-recovery"><button type="button" onClick={()=>{hold(false);setRetry(v=>v+1)}}>{text('আবার চেষ্টা করুন','Retry video')}</button><a href={'https://www.youtube.com/watch?v='+videoId} target="_blank" rel="noopener">{text('YouTube-এ দেখুন','Watch on YouTube')}</a></div></>:<><button type="button" aria-label="Play video" disabled={!ready} onPointerDown={startIntent} onPointerCancel={()=>{if(!started.current){intent.current=false;clearTimeout(watchdog.current);hold(false)}}} onKeyDown={e=>{if(e.key==='Enter'||e.key===' ')startIntent()}} onClick={play}>{ready?text('ভিডিও চালান','Play video'):text('প্লেয়ার লোড হচ্ছে…','Loading player…')}</button>{!ready&&<button type="button" className="video-loading-retry" onClick={()=>setRetry(v=>v+1)}>{text('পুনরায় লোড','Retry loading')}</button>}</>}</div>}{played&&blocked&&<small className="video-native-hint" role="status">{text('ভিডিওর নিজস্ব Play বাটনে চাপুন','Press Play inside the YouTube player')}</small>}</div>
}
