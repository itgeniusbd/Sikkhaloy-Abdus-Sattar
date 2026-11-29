import {Link} from 'react-router-dom'
import {useEffect,useRef,useState,useCallback} from 'react'
import {HERO_SLIDES} from '../data/site.js'
import {useApp} from '../context/AppContext.jsx'
import {useLang} from '../context/LanguageContext.jsx'
import {youtubeUrlId} from '../lib/youtube.js'
import {createCarouselClock} from '../lib/carouselClock.js'
import {IconArrow} from './Icons.jsx'
import YouTubeSlide from './YouTubeSlide.jsx'
export default function HeroSlider(){
 const{heroSlides,site}=useApp(),{slideText,lang}=useLang(),fill=v=>typeof v==='string'?v.replace(/\{name\}/gi,site?.name||''):v,slides=(heroSlides?.length?heroSlides:HERO_SLIDES).map(slideText).map(x=>({...x,eyebrow:fill(x.eyebrow),title:fill(x.title),text:fill(x.text)}))
 const[index,setIndex]=useState(0),[imageFailed,setImageFailed]=useState(false)
 const clock=useRef(null),stopVideo=useRef(null),held=useRef(false),pauseRef=useRef(false),totalRef=useRef(slides.length),touch=useRef(null),pauseWhy=useRef({hover:false,focus:false,touch:false,motion:false})
 totalRef.current=slides.length
 const total=slides.length,active=slides[index]||slides[0],videoId=active?.type==='youtube'?youtubeUrlId(active.youtubeUrl):''
 const onHold=useCallback(value=>{held.current=value;clock.current?.setHeld(value)},[])
 useEffect(()=>{const c=createCarouselClock({advance:()=>{stopVideo.current?.();held.current=false;setIndex(i=>(i+1)%totalRef.current)}});clock.current=c;c.setEnabled(totalRef.current>1);c.setPaused(pauseRef.current);c.setHeld(held.current);return()=>{c.dispose();if(clock.current===c)clock.current=null}},[])
 useEffect(()=>{held.current=false;clock.current?.setHeld(false);clock.current?.setEnabled(total>1);setImageFailed(false)},[index,active?.id,videoId,total])
 useEffect(()=>setIndex(0),[total])
 useEffect(()=>setImageFailed(false),[active?.image])
 function go(i){if((i+total)%total===index)return;stopVideo.current?.();held.current=false;clock.current?.setHeld(false);clock.current?.reset();setIndex((i+total)%total)}
 // Autoplay pauses while hovered, while focus is inside, while a finger is down, and always under prefers-reduced-motion.
 function pauseFor(reason,value){pauseWhy.current={...pauseWhy.current,[reason]:value};const w=pauseWhy.current;pauseRef.current=w.hover||w.focus||w.touch||w.motion;clock.current?.setPaused(pauseRef.current)}
 useEffect(()=>{if(typeof window==='undefined'||!window.matchMedia)return;const mq=window.matchMedia('(prefers-reduced-motion: reduce)');const apply=()=>pauseFor('motion',mq.matches);apply();mq.addEventListener?.('change',apply);return()=>mq.removeEventListener?.('change',apply)},[])
 if(!active)return null
 return <div className={`hero-slider academy-slider ${/\/academy-crest\.jpg(?:\?|$)/.test(active.image||'')?'is-crest-slider':''} ${videoId?'is-video-slider':''}`} role="region" aria-label="Academy highlights" aria-roledescription="carousel" onKeyDown={e=>{if(e.key==='ArrowRight'){e.preventDefault();go(index+1)}if(e.key==='ArrowLeft'){e.preventDefault();go(index-1)}}} onMouseEnter={()=>pauseFor('hover',true)} onMouseLeave={()=>pauseFor('hover',false)} onFocus={()=>pauseFor('focus',true)} onBlur={e=>{if(!e.currentTarget.contains(e.relatedTarget))pauseFor('focus',false)}} onTouchCancel={()=>pauseFor('touch',false)} onTouchStart={e=>{touch.current=e.touches[0]?.clientX;pauseFor('touch',true)}} onTouchEnd={e=>{pauseFor('touch',false);if(active.type==='youtube')return;const delta=(e.changedTouches[0]?.clientX||0)-(touch.current||0);if(Math.abs(delta)>65)go(index+(delta<0?1:-1))}}>
 <article className={`hero-slide is-active ${videoId?'is-video':''} ${/\/academy-crest\.jpg(?:\?|$)/.test(active.image||'')?'is-crest':''}`} key={`${active.id||'slide'}-${index}`} aria-label={`${index+1} / ${total}`}>
 {videoId?<div className="academy-video"><YouTubeSlide key={videoId} videoId={videoId} title={active.title} onHold={onHold} stopRef={stopVideo}/><div className="academy-video-caption"><strong>{active.title}</strong><p>{active.text}</p></div></div>:<><img src={active.image} alt={active.title} onError={()=>setImageFailed(true)} style={imageFailed?{visibility:'hidden'}:undefined}/>{imageFailed&&<p className="hero-media-error" role="status">Image unavailable. Please check the saved image in admin.</p>}<div className="hero-overlay"><div className="container hero-caption"><p className="eyebrow">{active.eyebrow}</p><h1>{active.title}</h1><p>{active.text}</p><Link className="academy-hero-link" to="/apply-online">{lang==='bn'?'\u09ad\u09b0\u09cd\u09a4\u09bf\u09b0 \u0986\u09ac\u09c7\u09a6\u09a8':'Admission'} <IconArrow/></Link></div></div></>}
 </article>
 {total>1&&<><button type="button" className="hero-arrow is-prev" aria-label="Previous slide" onClick={()=>go(index-1)}><IconArrow style={{transform:'rotate(180deg)'}}/></button><button type="button" className="hero-arrow is-next" aria-label="Next slide" onClick={()=>go(index+1)}><IconArrow/></button><div className="hero-dots">{slides.map((s,i)=><button key={s.id||i} type="button" className={i===index?'is-active':''} aria-label={`Slide ${i+1}`} aria-current={i===index?'true':undefined} onClick={()=>go(i)}/>)}</div></>}
 </div>
}
