import CmsBody from '../lib/cmsText.jsx'
import { Link, Navigate, useParams } from 'react-router-dom'
import { useApp } from '../context/AppContext.jsx'
import { useLang } from '../context/LanguageContext.jsx'
import Sidebar from '../components/Sidebar.jsx'
import { isEvent, postHref, categoryLabel, categoryKey, publicPost } from '../lib/postCategories.js'
export default function BlogDetail({backTo}){const {id}=useParams(),{posts,loading,postsError}=useApp(),{t,lang,postText}=useLang(),post=(posts||[]).filter(publicPost).find(p=>String(p.id)===String(id)),eventSurface=backTo==='/events';
 if(loading)return <section className="page-pad container"><p role="status">{lang==='bn'?'লোড হচ্ছে…':'Loading…'}</p></section>;
 if(postsError)return <section className="page-pad container"><p role="alert">{lang==='bn'?'পোস্ট এখন পাওয়া যাচ্ছে না।':'Posts are temporarily unavailable.'}</p></section>;
 if(!post)return <section className="page-pad container"><h1>{t('common.notFoundPost')}</h1><Link to={backTo||'/blog'}>{t('common.backBlog')}</Link></section>;
 if(isEvent(post)!==eventSurface)return <Navigate replace to={postHref(post)}/>;
 const item=postText(post),listPath=eventSurface?'/events':'/notices?category='+encodeURIComponent(categoryKey(post.category));return <section className="page-pad detail-page cms-post-detail"><div className="container detail-grid"><article>{post.image&&<img className="detail-hero" src={post.image} alt={item.title}/>}<p className="eyebrow">{categoryLabel(post.category,lang)}</p><h1 className="page-title">{item.title}</h1><CmsBody className="lead cms-post-text" text={item.body||item.excerpt} /><Link to={listPath} className="more-link">{t('common.backBlog')}</Link></article><Sidebar scope={eventSurface?'events':'notice'}/></div></section>}
