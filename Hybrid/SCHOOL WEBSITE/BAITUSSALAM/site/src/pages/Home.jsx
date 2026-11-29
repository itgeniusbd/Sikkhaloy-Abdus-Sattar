import PublicPeopleStatus from '../components/PublicPeopleStatus.jsx'
import HomeIntroduction from '../components/HomeIntroduction.jsx'
import BranchStats from '../components/BranchStats.jsx'
import { mediaUrl } from '../lib/api.js'
import BranchCards from '../components/BranchCards.jsx'
import { useState } from 'react'
import { Link } from 'react-router-dom'
import CampusFeatures from '../components/CampusFeatures.jsx'
import { useApp } from '../context/AppContext.jsx'
import { useLang } from '../context/LanguageContext.jsx'
import HeroSlider from '../components/HeroSlider.jsx'
import PeopleSlider from '../components/PeopleSlider.jsx'
import BirthdayWishes from '../components/BirthdayWishes.jsx'
import DonationBand from '../components/DonationBand.jsx'
import { IconArrow, IconCheck, IconMail, IconPhone, IconPin, IconUser, SERVICE_ICONS } from '../components/Icons.jsx'

export default function Home() {
  const { sendMessage, pages, site, institute, eduStats, teachers, birthdays, publicPeopleStatus } = useApp()
  const { t, pageText } = useLang()
  const { about, contact: cmsContact } = pageText(pages)
  const contact = {
    ...cmsContact,
    phone: site.phone || cmsContact.phone,
    whatsapp: site.whatsapp || cmsContact.whatsapp,
    email: site.email || cmsContact.email,
    address: cmsContact.address || site.address,
  }
  const [quote, setQuote] = useState({ name: '', phone: '', email: '', address: '', message: '' })
  const [sent, setSent] = useState(false)
  const [quoteError, setQuoteError] = useState('')
  const [quoteBusy, setQuoteBusy] = useState(false)

  async function sendQuote(e) {
    e.preventDefault()
    setQuoteBusy(true)
    setQuoteError('')
    setSent(false)
    try {
      await sendMessage(quote)
      setSent(true)
      setQuote({ name: '', phone: '', email: '', address: '', message: '' })
    } catch (err) {
      setQuoteError(err.message || t('common.messageFailed'))
    } finally {
      setQuoteBusy(false)
    }
  }

  return (
    <>
      <section className="hero">
        <HeroSlider />
      </section>

      <HomeIntroduction/>
      <DonationBand />
      <section className="section stats-block">
        <div className="container">
          <p className="eyebrow">{t('home.statsEyebrow')}</p>
          <h2 className="section-title">{t('home.statsTitle')}</h2>
          <BranchStats><div className="stat-cards">
            <article className="stat-card">
              <strong>{institute.schoolID ? Number(eduStats.students || 0).toLocaleString() : '—'}</strong>
              <span>{t('home.students')}</span>
            </article>
            <article className="stat-card">
              <strong>{institute.schoolID ? Number(eduStats.teachers || 0).toLocaleString() : '—'}</strong>
              <span>{t('home.teachers')}</span>
            </article>
            <article className="stat-card">
              <strong>{institute.schoolID ? Number(eduStats.staff || 0).toLocaleString() : '—'}</strong>
              <span>{t('home.staff')}</span>
            </article>
            <article className="stat-card">
              <strong>{institute.schoolID ? Number(eduStats.classes?.length || 0).toLocaleString() : '—'}</strong>
              <span>{t('home.classes')}</span>
            </article>
          </div></BranchStats>
        </div>
      </section>

      <section className="section people-block">
        <div className="container">
          <p className="eyebrow">{t('home.teachersEyebrow')}</p>
          <h2 className="section-title">{t('home.teachersTitle')}</h2>
          <PublicPeopleStatus status={publicPeopleStatus.teachers}/><PeopleSlider people={teachers} resetKey="teachers" emptyLabel={['ok','none'].includes(publicPeopleStatus.teachers)?t('home.noTeachers'):undefined} />
        </div>
      </section>

      {(
        <BirthdayWishes
          people={birthdays}
          status={publicPeopleStatus.birthdays}
          eyebrow={t('home.birthdayEyebrow')}
          title={t('home.birthdayTitle')}
          rollLabel={t('home.roll')}
        />
      )}

      <CampusFeatures />

      <section className="section about-block">
        <div className="container about-grid">
          <div className="about-photo">
            <span className="tri" />
            <img src={about.image} alt={about.title} />
          </div>
          <div>
            <p className="eyebrow">{about.eyebrow}</p>
            <h2 className="section-title">{about.title}</h2>
            <p className="lead">{about.lead}</p>
            <div className="feature-grid">
              {(about.features || []).map((f) => (
                <div key={f} className="check-item">
                  <span className="check">
                    <IconCheck />
                  </span>
                  <span>{f}</span>
                </div>
              ))}
            </div>
            <Link to="/about" className="btn-outline">
              {t('common.learnMore')} <IconArrow />
            </Link>
          </div>
        </div>
      </section>

      <section className="section quote-block">
        <div className="container quote-grid">
          <div>
            <p className="eyebrow">{contact.eyebrow}</p>
            <h2 className="section-title">{contact.title}</h2>
            <p className="lead">{contact.lead}</p>
            <div className="help-box">
              <IconPhone />
              <div>
                <strong>{t('common.needHelp')}</strong>
                <a href={`tel:${String(contact.phone || '').replace(/\s/g, '')}`}>{contact.phone}</a>
                <p>{contact.address}</p>
              </div>
            </div>
          </div>

          <form className="quote-form" onSubmit={sendQuote}>
            <label>
              {t('common.yourName')}
              <span>
                <input required value={quote.name} onChange={(e) => setQuote({ ...quote, name: e.target.value })} placeholder={t('common.namePh')} />
                <IconUser />
              </span>
            </label>
            <label>
              {t('common.yourPhone')}
              <span>
                <input required value={quote.phone} onChange={(e) => setQuote({ ...quote, phone: e.target.value })} placeholder={t('common.phonePh')} />
                <IconPhone />
              </span>
            </label>
            <label>
              {t('common.yourEmail')}
              <span>
                <input type="email" required value={quote.email} onChange={(e) => setQuote({ ...quote, email: e.target.value })} placeholder={t('common.emailPh')} />
                <IconMail />
              </span>
            </label>
            <label>
              {t('common.yourAddress')}
              <span>
                <input value={quote.address} onChange={(e) => setQuote({ ...quote, address: e.target.value })} placeholder={t('common.addressPh')} />
                <IconPin />
              </span>
            </label>
            <label className="full">
              {t('common.yourMessage')}
              <span>
                <textarea required rows="4" value={quote.message} onChange={(e) => setQuote({ ...quote, message: e.target.value })} placeholder={t('common.messagePh')} />
                <IconMail />
              </span>
            </label>
            {quoteError && <p className="form-error">{quoteError}</p>}
            <button className="btn-orange full" type="submit" disabled={quoteBusy}>
              {quoteBusy ? t('common.sending') : sent ? t('common.messageSent') : t('common.sendMessage')}
            </button>
          </form>
        </div>
      </section>
    </>
  )
}
