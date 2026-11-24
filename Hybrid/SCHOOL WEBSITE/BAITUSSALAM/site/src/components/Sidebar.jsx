import { Link } from 'react-router-dom'
import { useApp } from '../context/AppContext.jsx'
import { useLang } from '../context/LanguageContext.jsx'
import { isEvent, postHref, categoryLabel, publicPost } from '../lib/postCategories.js'
export default function Sidebar({scope}){const {posts}=useApp(),{t,lang,postText}=useLang(),list=(posts||[]).filter(publicPost).filter(p=>scope==='events'?isEvent(p):scope==='notice'?!isEvent(p):true);return <aside className="sidebar"><div className="side-box"><h3>{t('common.recentPost')}</h3><ul className="recent-list">{list.map(post=>{const item=postText(post);return <li key={post.id}><Link to={postHref(post)}>{post.image&&<img src={post.image} alt="" loading="lazy"/>}<div><small>{categoryLabel(post.category,lang)}</small><strong>{item.title}</strong></div></Link></li>})}</ul></div></aside>}
