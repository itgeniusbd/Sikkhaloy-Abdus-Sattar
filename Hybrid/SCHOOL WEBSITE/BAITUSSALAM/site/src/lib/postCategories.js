import { BLOG_CATEGORIES } from '../data/site.js'
export const POST_CATEGORIES=BLOG_CATEGORIES;
const aliases={news:'news',notice:'notice',notices:'notice',event:'events',events:'events',academic:'academic',academics:'academic',sport:'sports',sports:'sports',admission:'admission',admissions:'admission','সংবাদ':'news','খবর':'news','নোটিশ':'notice','ইভেন্ট':'events','ইভেন্টস':'events','অনুষ্ঠান':'events','একাডেমিক':'academic','খেলাধুলা':'sports','ভর্তি':'admission'};
export function categoryKey(value){const key=String(value||'News').normalize('NFKC').trim().toLowerCase();return aliases[key]||key;}
const bn={news:'সংবাদ',events:'ইভেন্ট',academic:'একাডেমিক',sports:'সংবাদ',admission:'ভর্তি',notice:'পুরোনো নোটিশ',sikkhaloy:'শিক্ষালয়ের নোটিশ'};
export function categoryLabel(value,lang){const key=categoryKey(value);if(key==='sikkhaloy')return lang==='bn'?'শিক্ষালয়ের নোটিশ':'Sikkhaloy notices';if(key==='sports')return lang==='bn'?'সংবাদ':'News';return lang==='bn'?(bn[key]||String(value)):(key==='notice'?'Legacy notices':POST_CATEGORIES.find(x=>categoryKey(x)===key)||String(value));}
export const isEvent=post=>categoryKey(post?.category)==='events';
export const isSportsCategory=value=>categoryKey(value)==='sports';
export const postHref=post=>(isEvent(post)?'/events/':'/notice/')+encodeURIComponent(post.id);
export function noticeCategories(posts){const list=POST_CATEGORIES.filter(x=>categoryKey(x)!=='events'&&categoryKey(x)!=='sports');for(const post of (posts||[]).filter(publicPost)){if(!isEvent(post)&&!isSportsCategory(post.category)&&!list.some(x=>categoryKey(x)===categoryKey(post.category)))list.push(post.category||'News');}return list;}

export function publicPost(p){return p&&p.visibility!=='private'&&p.visibility!=='hidden'&&p.is_public!==false&&p.is_public!==0&&p.is_public!=='0'&&p.visible!==false&&p.visible!==0&&p.visible!=='0'&&p.published!==false&&p.published!==0&&p.published!=='0'&&p.is_published!==false&&p.is_published!==0&&p.is_published!=='0'&&(!p.status||['published','public','visible'].includes(String(p.status).toLowerCase()));}
function stamp(item){return Date.parse(item.createdAt||item.created_at||item.date||item.published_at||'')||0}
function excerptOf(text,max=140){const plain=String(text||'').replace(/<[^>]+>/g,' ').replace(/\s+/g,' ').trim();return plain.length<=max?plain:plain.slice(0,max).trim()+'…'}
export function hubAllItems(notices,posts){
  const noticeItems=(notices||[]).filter(n=>n?.title&&n.id!=null).map((n,i)=>({key:'sikkhaloy:'+n.id,source:'sikkhaloy',href:'/notices/'+encodeURIComponent(n.id),title:n.title,excerpt:excerptOf(n.body||n.excerpt||''),image:n.image||n.imageUrl||'',date:n.date||n.createdAt||n.created_at||'',category:'sikkhaloy',order:i,stamp:stamp(n)}));
  const postItems=(posts||[]).filter(p=>publicPost(p)&&p.title&&p.id!=null&&!isEvent(p)).map((p,i)=>({key:'cms:'+p.id,source:'cms',href:postHref(p),title:p.titleBn||p.title,excerpt:excerptOf(p.excerpt||p.body||''),image:p.image||'',date:p.date||p.createdAt||p.created_at||'',category:isSportsCategory(p.category)?'News':(p.category||'News'),order:i,stamp:stamp(p)}));
  const all=[...noticeItems,...postItems],seen=new Set();
  return all.sort((a,b)=>b.stamp-a.stamp||a.order-b.order).filter(item=>{if(seen.has(item.key))return false;seen.add(item.key);return true});
}
export function tickerItems(notices,posts,limit=20){const all=[...(notices||[]).filter(n=>n?.title&&n.id!=null).map(n=>({...n,source:'sikkhaloy',href:'/notices/'+encodeURIComponent(n.id)})),...(posts||[]).filter(p=>publicPost(p)&&p.title&&p.id!=null).map(p=>({...p,source:'cms',href:postHref(p)}))],seen=new Set();return all.map((p,i)=>({...p,order:i,stamp:Date.parse(p.createdAt||p.created_at||p.date||'')||0})).sort((a,b)=>b.stamp-a.stamp||a.order-b.order).filter(p=>{const k=p.source+':'+p.id;if(seen.has(k))return false;seen.add(k);return true}).slice(0,limit);}
