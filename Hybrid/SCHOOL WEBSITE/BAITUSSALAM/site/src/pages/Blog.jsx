import { Link } from 'react-router-dom'
import { useApp } from '../context/AppContext.jsx'
import { useLang } from '../context/LanguageContext.jsx'
import { categoryKey, categoryLabel, isEvent, postHref, publicPost } from '../lib/postCategories.js'
export default function Blog({category,embedded=false,eyebrowKey='pages.blogEyebrow',titleKey='pages.blogTitle',emptyKey='common.noPosts'}) {
 const {posts,loading,postsError}=useApp();const {t,lang,postText}=useLang();
 const list=(posts||[]).filter(publicPost).filter(p=>category?categoryKey(p.category)===categoryKey(category):!isEvent(p));
 const body=<>{!embedded&&<><p className="eyebrow">{t(eyebrowKey)}</p><h1 className="page-title">{t(titleKey)}</h1></>}{loading?<p role="status">{lang==='bn'?'লোড হচ্ছে…':'Loading…'}</p>:postsError?<p role="alert">{lang==='bn'?'পোস্ট এখন পাওয়া যাচ্ছে না। আবার চেষ্টা করুন।':'Posts are temporarily unavailable. Please try again.'}</p>:<div className="project-grid cms-post-grid">{!list.length&&<p className="lead">{t(emptyKey)}</p>}{list.map(post=>{const item=postText(post),href=postHref(post);return <article key={post.id} className="project-card">{post.image&&<Link to={href} className="card-media"><img loading="lazy" src={post.image} alt={item.title}/></Link>}<div className="card-body"><p className="card-loc">{categoryLabel(post.category,lang)}</p><h3><Link to={href}>{item.title}</Link></h3><p className="cms-post-text">{item.excerpt}</p><Link to={href} className="card-cta">{t('common.readMore')}</Link></div></article>})}</div>}</>;
 return embedded?body:<section className="page-pad"><div className="container">{body}</div></section>
}
