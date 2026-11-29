import { useState } from 'react'
import { Link } from 'react-router-dom'
import { useApp } from '../context/AppContext.jsx'
import { useLang } from '../context/LanguageContext.jsx'
import { mediaUrl } from '../lib/api.js'
import { useHomeIntro, introLocale } from '../lib/homeIntro.js'
import { IconArrow, IconBook, IconGraduation, IconQuran, IconStarMoon } from './Icons.jsx'
import BranchCards from './BranchCards.jsx'

function excerptParagraphs(text, maxChars = 480) {
  const parts = String(text || '')
    .replace(/\r\n/g, '\n')
    .split(/\n\s*\n/)
    .map((part) => part.trim())
    .filter(Boolean)
  if (!parts.length) return []
  const first = parts[0]
  if (first.length <= maxChars && parts.length === 1) return [first]
  if (first.length <= maxChars) {
    const second = parts[1] || ''
    if (second && first.length + second.length + 1 <= maxChars) return [first, second]
    return [first]
  }
  const sentences = first.split(/(?<=[।.?!])\s+/).filter(Boolean)
  const out = []
  let n = 0
  for (const sentence of sentences) {
    if (out.length && n + sentence.length > maxChars) break
    out.push(sentence)
    n += sentence.length + 1
    if (n >= 400 && out.length >= 2) break
  }
  return [out.join(' ').trim() || first.slice(0, maxChars).trim()]
}

const CHIPS_BN = [
  { icon: IconStarMoon, label: 'নূরানী ও নাজেরা' },
  { icon: IconQuran, label: 'হিফজুল কোরআন' },
  { icon: IconBook, label: 'কিতাব (মাদানী নেসাব)' },
  { icon: IconGraduation, label: 'ইফতা' },
]

const CHIPS_EN = [
  { icon: IconStarMoon, label: 'Nurani & Nazera' },
  { icon: IconQuran, label: 'Hifzul Quran' },
  { icon: IconBook, label: 'Kitab (Madani Nesab)' },
  { icon: IconGraduation, label: 'Ifta' },
]

export default function HomeIntroduction() {
  const { site, institute } = useApp()
  const { lang } = useLang()
  const { value } = useHomeIntro()
  const content = introLocale(value, lang)
  const [failed, setFailed] = useState('')
  const image = mediaUrl(value.image || institute.logoUrl || '/institution-mark.svg')
  const paragraphs = excerptParagraphs(content.text)
  const chips = lang === 'en' ? CHIPS_EN : CHIPS_BN
  const cta = lang === 'bn' ? value.ctaLabelBn || 'আমাদের সম্পর্কে' : value.ctaLabelEn || 'About us'

  return (
    <section className="section academy-intro">
      <div className="container academy-intro-grid home-intro-grid">
        <div className="home-intro-copy">
          <h2 className="section-title">{content.title || site.name}</h2>
          {content.textLang !== lang ? (
            <small className="home-intro-language">{lang === 'en' ? 'Original Bengali text' : 'ইংরেজি মূল লেখা'}</small>
          ) : null}
          <div className="home-intro-paragraphs home-intro-excerpt" lang={content.textLang}>
            {paragraphs.map((paragraph) => (
              <p key={paragraph.slice(0, 40)}>{paragraph}</p>
            ))}
          </div>
          <ul className="home-intro-chips">
            {chips.map((chip) => {
              const Icon = chip.icon
              return (
                <li key={chip.label} className="home-intro-chip">
                  <Icon />
                  <span>{chip.label}</span>
                </li>
              )
            })}
          </ul>
          <Link className="btn-orange home-intro-cta" to="/about">
            <span>{cta}</span>
            <IconArrow />
          </Link>
        </div>
        <div className="home-intro-media">
          <img
            src={failed === image ? mediaUrl('/institution-mark.svg') : image}
            alt={content.alt || content.title}
            onError={() => setFailed(image)}
            loading="lazy"
          />
        </div>
      </div>
      <div className="container">
        <BranchCards showPhones={false} />
      </div>
    </section>
  )
}