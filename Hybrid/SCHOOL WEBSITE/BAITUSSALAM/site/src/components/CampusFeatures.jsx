import { Link } from 'react-router-dom'
import { useLang } from '../context/LanguageContext.jsx'
import { useCampusFeatures, campusLocale, campusHeader } from '../lib/campusFeatures.js'
import { IconArrow } from './Icons.jsx'
import { CampusIcon } from './CampusIcons.jsx'

/** "ক্যাম্পাস জীবন" cards. Edited in Admin → About (আমাদের সম্পর্কে) → ক্যাম্পাস জীবন কার্ড. */
export default function CampusFeatures({ withSection = true }) {
  const { t, lang } = useLang()
  const { items, value } = useCampusFeatures()
  if (!items.length) return null
  const head = campusHeader(value, lang)
  const body = (
    <div className="container campus-features" id="campus-life">
      {head.eyebrow ? <p className="eyebrow">{head.eyebrow}</p> : null}
      {head.title ? <h2 className="section-title">{head.title}</h2> : null}
      <div className="service-grid">
        {items.map((it) => {
          const text = campusLocale(it, lang)
          const external = /^https?:\/\//.test(it.link || '')
          return (
            <article key={it.id} className="service-card">
              <span className="svc-icon-wrap"><CampusIcon name={it.icon} className="svc-icon" /></span>
              <div>
                <h3>{text.title}</h3>
                {text.desc ? <p>{text.desc}</p> : null}
                {it.link ? (
                  external ? (
                    <a href={it.link} className="more-link" target="_blank" rel="noopener noreferrer">{t('common.moreAbout')} <IconArrow /></a>
                  ) : (
                    <Link to={it.link} className="more-link">{t('common.moreAbout')} <IconArrow /></Link>
                  )
                ) : null}
              </div>
            </article>
          )
        })}
      </div>
    </div>
  )
  return withSection ? <section className="section campus-section">{body}</section> : <div className="campus-section-inline" style={{ marginTop: 72 }}>{body}</div>
}
