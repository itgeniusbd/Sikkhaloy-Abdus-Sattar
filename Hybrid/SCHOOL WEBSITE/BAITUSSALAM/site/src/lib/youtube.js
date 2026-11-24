export function youtubeUrlId(value) {
 if(typeof value !== 'string' || value.length>2048) return ''
 try { const u=new URL(value.trim()); if(u.protocol!=='https:'||u.username||u.password||(u.port&&u.port!=='443'))return ''
 let id=''; const h=u.hostname.toLowerCase()
 if(h==='youtu.be'||h==='www.youtu.be'){if(!/^\/[A-Za-z0-9_-]{11}$/.test(u.pathname))return '';id=u.pathname.slice(1)}
 else if(['youtube.com','www.youtube.com','m.youtube.com','youtube-nocookie.com','www.youtube-nocookie.com'].includes(h)){
 if(u.pathname==='/watch'&&!h.includes('nocookie'))id=u.searchParams.getAll('v').length===1?(u.searchParams.get('v')||''):''
 else if(/^\/embed\/[A-Za-z0-9_-]{11}$/.test(u.pathname))id=u.pathname.split('/')[2]
 }
 return /^[A-Za-z0-9_-]{11}$/.test(id)?id:''
 } catch {return ''}
}
export function normalizeHeroSlide(slide,i=0){
 const type=slide.type||'image';if(!['image','youtube'].includes(type))throw new Error(`Slide ${i+1}: unsupported media type`)
 const id=type==='youtube'?youtubeUrlId(slide.youtubeUrl):''
 if(type==='youtube'&&!id)throw new Error(`Slide ${i+1}: enter a valid HTTPS YouTube watch, youtu.be or embed URL`)
 return {id:slide.id||`slide-${i+1}`,type,image:slide.image||'',youtubeUrl:id?`https://www.youtube.com/watch?v=${id}`:'',videoId:id,eyebrow:slide.eyebrow||'',title:slide.title||'',text:slide.text||''}
}
export function shouldAutoAdvance(type,paused,focused){return !paused&&!focused}
export function youtubeId(value){
 const text=String(value||'').trim();if(/^[A-Za-z0-9_-]{11}$/.test(text))return text
 const url=/^https?:\/\//i.test(text)?text.replace(/^http:/i,'https:'):`https://${text}`
 const normal=youtubeUrlId(url);if(normal)return normal
 try{const u=new URL(url);if(u.protocol!=='https:'||u.username||u.password||(u.port&&u.port!=='443')||!['youtube.com','www.youtube.com','m.youtube.com'].includes(u.hostname))return '';const m=u.pathname.match(/^\/shorts\/([A-Za-z0-9_-]{11})$/);return m?m[1]:''}catch{return ''}
}
export function youtubeEmbed(input){const id=youtubeId(input);return id?`https://www.youtube-nocookie.com/embed/${id}?autoplay=0&playsinline=1`:''}
export function youtubeThumb(input){const id=youtubeId(input);return id?`https://img.youtube.com/vi/${id}/hqdefault.jpg`:''}