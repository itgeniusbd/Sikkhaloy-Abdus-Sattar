import { Link, Navigate, useParams, useSearchParams } from 'react-router-dom'
import { useRef } from 'react'
import { useApp } from '../context/AppContext.jsx'
import { useLang } from '../context/LanguageContext.jsx'
import { categoryKey, categoryLabel, hubAllItems, isSportsCategory, noticeCategories } from '../lib/postCategories.js'
import Blog from './Blog.jsx'

function dateText(value, lang) {
  if (!value) return ''
  const d = new Date(value)
  return Number.isNaN(d.getTime())
    ? value
    : d.toLocaleDateString(lang === 'bn' ? 'bn-BD' : 'en-GB', { day: 'numeric', month: 'short', year: 'numeric' })
}

function AllItems({ items, lang, t }) {
  if (!items.length) {
    return <p className="lead">{t('pages.noHubAll')}</p>
  }
  return (
    <div className="project-grid cms-post-grid">
      {items.map((item) => (
        <article key={item.key} className="project-card">
          {item.image ? (
            <Link to={item.href} className="card-media">
              <img loading="lazy" src={item.image} alt={item.title} />
            </Link>
          ) : null}
          <div className="card-body">
            <p className="card-loc">{categoryLabel(item.category, lang)}</p>
            {item.date ? <p className="notice-date">{dateText(item.date, lang)}</p> : null}
            <h3>
              <Link to={item.href}>{item.title}</Link>
            </h3>
            {item.excerpt ? <p className="cms-post-text">{item.excerpt}</p> : null}
            <Link to={item.href} className="card-cta">
              {t('common.readMore')}
            </Link>
          </div>
        </article>
      ))}
    </div>
  )
}

export default function EduNotice() {
  const { id } = useParams()
  const [params] = useSearchParams()
  const { notices, posts, loading, noticesError, postsError } = useApp()
  const { t, lang } = useLang()
  const tabsRef = useRef(null)
  const categories = noticeCategories(posts)
  const tabs = [
    { key: 'all', label: lang === 'bn' ? 'সব' : 'All' },
    { key: 'sikkhaloy', label: lang === 'bn' ? 'শিক্ষালয়ের নোটিশ' : 'Sikkhaloy notices' },
    ...categories.map((c) => ({ key: categoryKey(c), label: categoryLabel(c, lang) })),
  ]
  const requestedRaw = params.get('category')
  if (!id && isSportsCategory(requestedRaw || '')) {
    return <Navigate to="/notices" replace />
  }
  const requested = categoryKey(requestedRaw || 'all')
  const active = id ? 'sikkhaloy' : tabs.some((x) => x.key === requested) ? requested : 'all'
  const items = (notices || []).filter((x) => x?.title)
  const selected = id ? items.find((x) => String(x.id) === String(id)) : items[0]
  const allItems = hubAllItems(notices, posts)

  function keys(e) {
    const nodes = [...tabsRef.current.querySelectorAll('[role=tab]')]
    const i = nodes.indexOf(e.target)
    let n
    if (e.key === 'ArrowRight') n = (i + 1) % nodes.length
    else if (e.key === 'ArrowLeft') n = (i - 1 + nodes.length) % nodes.length
    else if (e.key === 'Home') n = 0
    else if (e.key === 'End') n = nodes.length - 1
    else return
    e.preventDefault()
    nodes[n].focus()
    nodes[n].click()
  }

  function tabTo(key) {
    return key === 'all' ? '/notices' : '/notices?category=' + encodeURIComponent(key)
  }

  return (
    <section className="page-pad notice-hub">
      <div className="container">
        <h1 className="page-title">{t('pages.noticesTitle')}</h1>
        <div
          className="notice-tabs"
          role="tablist"
          aria-label={lang === 'bn' ? 'নোটিশ ও পোস্টের বিভাগ' : 'Notice and post categories'}
          ref={tabsRef}
          onKeyDown={keys}
        >
          {tabs.map((tab) => (
            <Link
              key={tab.key}
              id={'tab-' + encodeURIComponent(tab.key)}
              role="tab"
              aria-selected={active === tab.key}
              aria-controls="notice-panel"
              tabIndex={active === tab.key ? 0 : -1}
              to={tabTo(tab.key)}
            >
              {tab.label}
            </Link>
          ))}
        </div>
        <div id="notice-panel" role="tabpanel" aria-labelledby={'tab-' + encodeURIComponent(active)} tabIndex="0">
          {active === 'all' ? (
            loading ? (
              <p role="status">{lang === 'bn' ? 'লোড হচ্ছে…' : 'Loading…'}</p>
            ) : (
              <>
                {noticesError && postsError ? (
                  <p role="alert">
                    {lang === 'bn' ? 'নোটিশ ও পোস্ট এখন পাওয়া যাচ্ছে না। আবার চেষ্টা করুন।' : 'Notices and posts are temporarily unavailable. Please try again.'}
                  </p>
                ) : (
                  <AllItems items={allItems} lang={lang} t={t} />
                )}
              </>
            )
          ) : active !== 'sikkhaloy' ? (
            <Blog embedded category={active} emptyKey="pages.noHubCategory" />
          ) : loading ? (
            <p role="status">{lang === 'bn' ? 'লোড হচ্ছে…' : 'Loading…'}</p>
          ) : noticesError ? (
            <p role="alert">
              {lang === 'bn' ? 'শিক্ষালয়ের নোটিশ এখন পাওয়া যাচ্ছে না। আবার চেষ্টা করুন।' : 'Sikkhaloy notices are temporarily unavailable. Please try again.'}
            </p>
          ) : !selected ? (
            <p className="lead">{id ? (lang === 'bn' ? 'নোটিশটি পাওয়া যায়নি।' : 'Notice not found.') : t('pages.noNotices')}</p>
          ) : (
            <div className="detail-grid">
              <article>
                <p className="eyebrow">{tabs.find((tab) => tab.key === 'sikkhaloy')?.label}</p>
                <h2 className="page-title">{selected.title}</h2>
                {selected.date && <p className="notice-date">{dateText(selected.date, lang)}</p>}
                {selected.body ? <div className="notice-body cms-post-text">{selected.body}</div> : <p>{t('pages.noNoticeBody')}</p>}
              </article>
              <aside className="sidebar">
                <div className="side-box">
                  <h3>{t('pages.recentNotices')}</h3>
                  <ul className="recent-list notice-side-list">
                    {items.map((item) => (
                      <li key={item.id}>
                        <Link className={String(item.id) === String(selected.id) ? 'is-active' : ''} to={'/notices/' + encodeURIComponent(item.id)}>
                          <div>
                            {item.date && <small>{dateText(item.date, lang)}</small>}
                            <strong>{item.title}</strong>
                          </div>
                        </Link>
                      </li>
                    ))}
                  </ul>
                </div>
              </aside>
            </div>
          )}
        </div>
      </div>
    </section>
  )
}
