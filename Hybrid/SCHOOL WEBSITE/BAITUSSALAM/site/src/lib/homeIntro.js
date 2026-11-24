import{useEffect,useState}from'react'
import defaults from '../../api/home_intro_defaults.json'
import{api}from'./api.js'
export{defaults as DEFAULT_HOME_INTRO}
export function useHomeIntro(){const[value,setValue]=useState(defaults),[error,setError]=useState(''),[loaded,setLoaded]=useState(false);useEffect(()=>{let active=true;api.homeIntro().then(v=>{if(active)setValue({...defaults,...v})}).catch(e=>{if(active)setError(e.message)}).finally(()=>{if(active)setLoaded(true)});return()=>{active=false}},[]);return{value,setValue,error,loaded}}
export function introLocale(v,lang){const choose=key=>v[key+(lang==='bn'?'Bn':'En')]||v[key+(lang==='bn'?'En':'Bn')]||'';return{title:choose('title'),text:choose('text'),alt:choose('imageAlt'),textLang:lang==='en'&&!v.textEn?'bn':lang==='bn'&&!v.textBn?'en':lang}}
