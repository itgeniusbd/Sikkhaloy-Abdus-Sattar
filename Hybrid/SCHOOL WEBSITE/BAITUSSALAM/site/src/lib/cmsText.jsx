import { Fragment } from 'react'
import { Link } from 'react-router-dom'
import { useApp } from '../context/AppContext.jsx'
import { useLang } from '../context/LanguageContext.jsx'
import { IconArrow, IconCheck } from '../components/Icons.jsx'

const URL_RE = /(https?:\/\/[^\s<>"']+)/g
const DEFAULT_LOGIN = 'https://hybrid.sikkhaloy.com/login'
const DEFAULT_PLAY = 'https://play.google.com/store/apps/details?id=com.sikkhaloy.hybrid'

export function autolinkText(text) {
  const raw = String(text || '')
  if (!raw) return null
  const parts = raw.split(URL_RE)
  return parts.map((part, i) =>
    /^https?:\/\//.test(part) ? (
      <a key={i} href={part} target="_blank" rel="noopener noreferrer">
        {part}
      </a>
    ) : (
      <Fragment key={i}>{part}</Fragment>
    )
  )
}

function parseToken(trimmed) {
  if (!trimmed.startsWith('[[') || !trimmed.endsWith(']]')) return null
  const parts = trimmed.slice(2, -2).split('|').map((part) => part.trim())
  return { name: parts[0] || '', url: parts[1] || '', label: parts[2] || '' }
}

function ApplyOnlineButton() {
  const { lang } = useLang()
  return (
    <Link to="/apply-online" className="btn-orange admit-apply">
      <span>{lang === 'bn' ? 'অনলাইনে আবেদন করুন' : 'Apply online'}</span>
      <IconArrow />
    </Link>
  )
}

function IconLoginMark() {
  return (
    <svg className="results-heading-icon" viewBox="0 0 24 24" width="22" height="22" fill="none" stroke="currentColor" strokeWidth="2" aria-hidden="true">
      <path d="M10 17l5-5-5-5" />
      <path d="M15 12H3" />
      <path d="M21 19V5a2 2 0 0 0-2-2h-6" />
    </svg>
  )
}

function IconAppMark() {
  return (
    <svg className="results-heading-icon" viewBox="0 0 24 24" width="22" height="22" fill="none" stroke="currentColor" strokeWidth="2" aria-hidden="true">
      <rect x="5" y="2" width="14" height="20" rx="2" />
      <path d="M12 18h.01" />
    </svg>
  )
}

function IconArchiveMark() {
  return (
    <svg className="results-heading-icon" viewBox="0 0 24 24" width="22" height="22" fill="none" stroke="currentColor" strokeWidth="2" aria-hidden="true">
      <path d="M3 7h18v4H3z" />
      <path d="M5 11v8h14v-8" />
      <path d="M10 15h4" />
    </svg>
  )
}

function PlayStoreBadge({ href, label }) {
  if (!href) return null
  return (
    <a className="play-badge" href={href} target="_blank" rel="noopener noreferrer" aria-label={label}>
      <svg viewBox="0 0 155 46" width="168" height="50" aria-hidden="true">
        <rect width="155" height="46" rx="8" fill="#000" />
        <path d="M10.8 9.2v27.6l15.3-13.8L10.8 9.2z" fill="#4285F4" />
        <path d="M28.4 25.3l-4.8-4.3 13.2-7.5-8.4 11.8z" fill="#FBBC04" />
        <path d="M10.8 36.8l17.6-11.5 4.8 4.3-22.4 7.2z" fill="#34A853" />
        <path d="M10.8 9.2 36.8 22.3 23.6 21 10.8 9.2z" fill="#EA4335" />
        <text x="46" y="17" fill="#fff" fontFamily="Arial, Helvetica, sans-serif" fontSize="8" fontWeight="400">GET IT ON</text>
        <text x="46" y="34" fill="#fff" fontFamily="Arial, Helvetica, sans-serif" fontSize="16" fontWeight="700">Google Play</text>
      </svg>
    </a>
  )
}

function parseSections(raw) {
  const lines = String(raw || '')
    .replace(/\r\n/g, '\n')
    .split('\n')
  const sections = []
  let current = null
  let apply = false
  let intro = []

  function start(title) {
    current = { title: title.trim(), rows: [], items: [], paragraphs: [], steps: [], login: null, playStore: null }
    sections.push(current)
  }

  for (const line of lines) {
    const trimmed = line.trim()
    if (!trimmed) continue
    const token = parseToken(trimmed)
    if (token?.name === 'apply-online') {
      apply = true
      continue
    }
    if (token?.name === 'login-results') {
      if (!current) start('Sikkhaloy থেকে ফলাফল দেখুন')
      current.login = { url: token.url || DEFAULT_LOGIN, label: token.label || '' }
      continue
    }
    if (token?.name === 'play-store') {
      if (!current) start('প্লে স্টোর থেকে অ্যাপ ডাউনলোড করুন')
      current.playStore = { url: token.url || '' }
      continue
    }
    if (trimmed.startsWith('## ')) {
      start(trimmed.slice(3))
      continue
    }
    if (!current) {
      intro.push(trimmed)
      continue
    }
    if (/^\d+[\.\)]\s+/.test(trimmed)) {
      current.steps.push(trimmed.replace(/^\d+[\.\)]\s+/, ''))
      continue
    }
    if (/^[-*•#]\s+/.test(trimmed)) {
      current.items.push(trimmed.replace(/^[-*•#]\s+/, ''))
      continue
    }
    if (trimmed.includes('|')) {
      const [label, ...rest] = trimmed.split('|')
      current.rows.push({ label: label.trim(), value: rest.join('|').trim() })
      continue
    }
    current.paragraphs.push(trimmed)
  }
  return { intro, sections, apply }
}

function sectionKind(section) {
  const title = section.title || ''
  if (section.login || (title.includes('Sikkhaloy') && title.includes('ফলাফল'))) return 'login'
  if (section.playStore || title.includes('প্লে স্টোর') || title.includes('অ্যাপ ডাউনলোড')) return 'app'
  if (title.includes('আর্কাইভ') || title.includes('পুরোনো ফলাফল')) return 'archive'
  if (title.includes('বয়সসীমা') || title.toLowerCase().includes('age')) return 'table'
  if (section.items.length) return 'checklist'
  return 'rows'
}

function ResultsCard({ section, kind, playUrl, lang }) {
  const loginUrl = section.login?.url || DEFAULT_LOGIN
  const loginLabel = section.login?.label || (lang === 'bn' ? 'লগইন করে ফলাফল দেখুন' : 'Log in to view results')
  const badgeUrl = (section.playStore?.url || playUrl || '').trim()
  const headingIcon = kind === 'login' ? <IconLoginMark /> : kind === 'app' ? <IconAppMark /> : <IconArchiveMark />

  return (
    <section className={`results-card is-${kind}`}>
      <h2 className="results-card-title">
        {headingIcon}
        <span>{section.title}</span>
      </h2>
      {section.paragraphs.map((p) => (
        <p key={p}>{p}</p>
      ))}
      {kind === 'login' && section.steps.length ? (
        <ol className="results-steps">
          {section.steps.map((step, i) => (
            <li key={step}>
              <span className="results-step-num">{i + 1}</span>
              <span>{step}</span>
            </li>
          ))}
        </ol>
      ) : null}
      {kind === 'app' && section.items.length ? (
        <ul className="results-benefits">
          {section.items.map((item) => (
            <li key={item}>
              <span className="check" aria-hidden="true"><IconCheck /></span>
              <span>{item}</span>
            </li>
          ))}
        </ul>
      ) : null}
      {kind === 'login' ? (
        <a className="btn-orange admit-apply results-login-btn" href={loginUrl} target="_blank" rel="noopener noreferrer">
          <span>{loginLabel}</span>
          <IconArrow />
        </a>
      ) : null}
      {kind === 'app' ? (
        <PlayStoreBadge href={badgeUrl} label={lang === 'bn' ? 'প্লে স্টোর থেকে অ্যাপ ডাউনলোড করুন' : 'Get it on Google Play'} />
      ) : null}
      {kind === 'archive' && section.rows.length ? (
        <div className="results-archive-actions">
          {section.rows.map((row) => (
            <a key={row.label} className="btn-outline results-archive-btn" href={row.value} target="_blank" rel="noopener noreferrer">
              <IconArchiveMark />
              <span>{row.label}</span>
            </a>
          ))}
        </div>
      ) : null}
    </section>
  )
}

function RichSections({ raw }) {
  const { lang } = useLang()
  const { settings } = useApp()
  const playUrl = settings.play_store_url !== undefined ? String(settings.play_store_url || '').trim() : DEFAULT_PLAY
  const { intro, sections, apply } = parseSections(raw)
  const resultsPage = sections.some((section) => ['login', 'app', 'archive'].includes(sectionKind(section)))
  return (
    <>
      {intro.map((p) => (
        <p key={p}>{autolinkText(p)}</p>
      ))}
      <div className={resultsPage ? 'results-sections' : 'admit-sections'}>
        {sections.map((section) => {
          const kind = sectionKind(section)
          if (kind === 'login' || kind === 'app' || kind === 'archive') {
            return <ResultsCard key={section.title} section={section} kind={kind} playUrl={playUrl} lang={lang} />
          }
          return (
            <section key={section.title} className={`admit-card is-${kind}`}>
              <h2>{section.title}</h2>
              {section.paragraphs.map((p) => (
                <p key={p}>{autolinkText(p)}</p>
              ))}
              {kind === 'table' && section.rows.length ? (
                <table className="admit-table">
                  <thead>
                    <tr>
                      <th>বিভাগ</th>
                      <th>বয়সসীমা</th>
                    </tr>
                  </thead>
                  <tbody>
                    {section.rows.map((row) => (
                      <tr key={row.label}>
                        <td>{row.label}</td>
                        <td>{row.value}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              ) : null}
              {kind !== 'table' && section.rows.length ? (
                <div className="admit-rows">
                  {section.rows.map((row) => (
                    <div key={row.label} className="admit-row">
                      <span>{row.label}</span>
                      <strong>{row.value}</strong>
                    </div>
                  ))}
                </div>
              ) : null}
              {section.items.length ? (
                <ul className="admit-check-list">
                  {section.items.map((item) => (
                    <li key={item} className="admit-check">
                      <span className="check" aria-hidden="true">
                        <IconCheck />
                      </span>
                      <span>{item}</span>
                    </li>
                  ))}
                </ul>
              ) : null}
            </section>
          )
        })}
      </div>
      {apply ? <div className="admit-apply-wrap"><ApplyOnlineButton /></div> : null}
    </>
  )
}

export default function CmsBody({ text, className = 'cms-body' }) {
  const raw = String(text || '').replace(/\r\n/g, '\n').trim()
  if (!raw) return null
  if (/^##\s/m.test(raw) || raw.includes('[[apply-online]]') || raw.includes('[[login-results]]') || raw.includes('[[play-store]]')) {
    return (
      <div className={`${className} cms-rich`}>
        <RichSections raw={raw} />
      </div>
    )
  }
  const blocks = raw
    .split(/\n{2,}/)
    .map((block) => block.trim())
    .filter(Boolean)
  return (
    <div className={className}>
      {blocks.map((block, i) => (
        <p key={i}>{autolinkText(block)}</p>
      ))}
    </div>
  )
}
