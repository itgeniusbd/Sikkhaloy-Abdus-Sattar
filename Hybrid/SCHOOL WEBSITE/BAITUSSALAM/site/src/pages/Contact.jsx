import ContactOrnament from '../components/ContactOrnament.jsx'
import { localizedField } from '../lib/institution.js'
import BranchCards from '../components/BranchCards.jsx'
import { useState } from 'react'
import { useApp } from '../context/AppContext.jsx'
import { useLang } from '../context/LanguageContext.jsx'
import { SITE } from '../data/site.js'
import { IconMail, IconPhone, IconPin, IconUser, IconWhatsApp } from '../components/Icons.jsx'
import { waHref } from '../lib/phone.js'

export default function Contact() {
  const { sendMessage, pages, site, institutionConfig } = useApp()
  const { t, pageText, lang } = useLang()
  // Merge phone/email from site settings, but keep CMS eyebrow/title/lead/address from pages.contact
  // (do not let site.about or other site keys blank out CMS intro text).
  const { contact: cms } = pageText(pages)
  const contact = {
    ...cms,
    phone: site.phone || cms.phone || SITE.phone,
    phone2: site.phone2 || SITE.phone2,
    whatsapp: site.whatsapp || cms.whatsapp || SITE.whatsapp,
    email: site.email || cms.email || SITE.email,
    address: cms.address || localizedField(institutionConfig.contact, 'address', lang) || site.address || SITE.address,
  }
  const [form, setForm] = useState({ name: '', phone: '', email: '', address: '', message: '' })
  const [sent, setSent] = useState(false)
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const fields = [
    ['name', 'yourName', 'text', IconUser],
    ['phone', 'yourPhone', 'tel', IconPhone],
    ['email', 'yourEmail', 'email', IconMail],
    ['address', 'yourAddress', 'text', IconPin],
  ]
  const phones = [...new Set([contact.phone || SITE.phone, site.phone2 || SITE.phone2].filter(Boolean))]

  async function submit(e) {
    e.preventDefault()
    setBusy(true)
    setError('')
    setSent(false)
    try {
      await sendMessage(form)
      setSent(true)
      setForm({ name: '', phone: '', email: '', address: '', message: '' })
    } catch (err) {
      setError(err.message || t('common.messageFailed'))
    } finally {
      setBusy(false)
    }
  }

  return (
    <section className="page-pad contact-page">
      <div className="container contact-primary">
        <header className="contact-heading">
          <ContactOrnament />
          {contact.eyebrow ? <p className="eyebrow contact-cms-eyebrow">{contact.eyebrow}</p> : null}
          <h1 className="page-title">{contact.title || (lang === 'bn' ? 'যোগাযোগ করুন' : 'Contact us')}</h1>
          {contact.lead ? <p className="lead contact-cms-lead">{contact.lead}</p> : null}
        </header>
        <div className="quote-grid contact-grid">
          <div className="contact-information">
            <h2 className="contact-panel-title">
              <IconPin />
              {lang === 'bn' ? 'আমাদের যোগাযোগের ঠিকানা' : 'Our contact addresses'}
            </h2>
            <BranchCards showPhones={false} />
            <div className="contact-common">
              <div className="academy-common-phones">
                {phones.map((phone) => (
                  <a key={phone} href={'tel:' + String(phone).replace(/[^\d+]/g, '')} aria-label={t('common.call') + ' ' + phone}>
                    <IconPhone />
                    {phone}
                  </a>
                ))}
              </div>
              <div className="contact-action-links">
                <a className="contact-whatsapp" href={waHref(contact.whatsapp, t('common.waContact'))} target="_blank" rel="noreferrer">
                  <IconWhatsApp />
                  {t('common.whatsapp')}
                </a>
                {contact.email ? (
                  <a className="contact-email" href={`mailto:${contact.email}`}>
                    <IconMail />
                    {contact.email}
                  </a>
                ) : null}
              </div>
              <p className="contact-summary" data-contact-address>
                <IconPin />
                {localizedField(institutionConfig.contact, 'address', lang) || contact.address}
              </p>
            </div>
          </div>
          <form className="quote-form contact-form" onSubmit={submit}>
            <h2 className="contact-panel-title">
              <IconMail />
              {lang === 'bn' ? 'বার্তা পাঠান' : 'Send a message'}
            </h2>
            {fields.map(([key, label, type, Icon]) => (
              <label key={key}>
                {t('common.' + label)}
                <span>
                  <input type={type} required={key !== 'address'} value={form[key]} onChange={(e) => setForm({ ...form, [key]: e.target.value })} />
                  <Icon />
                </span>
              </label>
            ))}
            <label className="full">
              {t('common.yourMessage')}
              <span>
                <textarea required rows="2" aria-label={t('common.yourMessage')} value={form.message} onChange={(e) => setForm({ ...form, message: e.target.value })} />
                <IconMail />
              </span>
            </label>
            {error ? <p className="form-error full">{error}</p> : null}
            <button className="btn-orange full" type="submit" disabled={busy}>
              {busy ? t('common.sending') : sent ? t('common.messageSent') : t('common.sendMessage')}
            </button>
          </form>
        </div>
      </div>
    </section>
  )
}
