import { Link } from 'react-router-dom'
import CampusFeatures from '../components/CampusFeatures.jsx'
import { useApp } from '../context/AppContext.jsx'
import { useLang } from '../context/LanguageContext.jsx'
import { IconArrow, IconCheck } from '../components/Icons.jsx'

function paragraphs(text) {
  return String(text || '')
    .replace(/\r\n/g, '\n')
    .split(/\n+/)
    .map((part) => part.trim())
    .filter(Boolean)
}

export default function About() {
  const { pages } = useApp()
  const { t, pageText } = useLang()
  const { about } = pageText(pages)
  const bodyParts = paragraphs(about.body)
  const lead = String(about.lead || '').trim()
  const leadParts = paragraphs(lead)
  const bodyDuplicateLead = lead && about.body && String(about.body).trim().startsWith(lead)
  const displayBody = bodyDuplicateLead
    ? bodyParts.slice(leadParts.length)
    : bodyParts.filter((part, index) => index !== 0 || part !== leadParts[0])
  const features = Array.isArray(about.features) ? about.features.filter(Boolean) : []

  return (
    <section className="page-pad about-page">
      <div className="container about-intro">
        <div className="about-photo">
          <span className="tri" />
          <img src={about.image} alt={about.title} />
        </div>
        <div className="about-intro-copy">
          <p className="eyebrow">{about.eyebrow}</p>
          <h1 className="page-title">{about.title}</h1>
          {lead ? <p className="lead">{lead}</p> : null}
          {features.length ? (
            <div className="feature-grid">
              {features.map((f) => (
                <div key={f} className="check-item">
                  <span className="check">
                    <IconCheck />
                  </span>
                  <span>{f}</span>
                </div>
              ))}
            </div>
          ) : null}
        </div>
      </div>

      <div className="container about-body">
        {displayBody.map((part) => (
          <p key={part.slice(0, 48)}>{part}</p>
        ))}
        <Link to="/contact" className="btn-outline">
          {t('common.learnMore')} <IconArrow />
        </Link>
      </div>

      <CampusFeatures withSection={false} />
    </section>
  )
}
