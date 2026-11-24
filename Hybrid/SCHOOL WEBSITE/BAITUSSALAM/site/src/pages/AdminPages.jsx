import { useEffect, useState } from 'react'
import { DEFAULT_PAGES } from '../data/site.js'
import { useApp } from '../context/AppContext.jsx'
import { useLang } from '../context/LanguageContext.jsx'
import { migratePageFields } from '../lib/pageFields.js'

function BiField({ labelBn, labelEn, valueBn, valueEn, onBn, onEn, multi = false, required = false }) {
  const { lang } = useLang()
  const t = (bn, en) => (lang === 'bn' ? bn : en)
  const Comp = multi ? 'textarea' : 'input'
  const extra = multi ? { rows: 3 } : {}
  return (
    <>
      <label className="full">
        {t(labelBn + ' (বাংলা)', labelBn + ' (Bengali)')}
        <span>
          <Comp required={required} value={valueBn || ''} onChange={(e) => onBn(e.target.value)} {...extra} />
        </span>
      </label>
      <label className="full">
        {t(labelEn + ' (ইংরেজি, ঐচ্ছিক)', labelEn + ' (English, optional)')}
        <span>
          <Comp value={valueEn || ''} onChange={(e) => onEn(e.target.value)} {...extra} />
        </span>
      </label>
    </>
  )
}

export default function AdminPages({ section }) {
  const { pages, savePages } = useApp()
  const { lang } = useLang()
  const t = (bn, en) => (lang === 'bn' ? bn : en)
  const [about, setAbout] = useState(() => migratePageFields({ ...DEFAULT_PAGES.about, ...pages.about }))
  const [contact, setContact] = useState(() => migratePageFields({ ...DEFAULT_PAGES.contact, ...pages.contact }))
  const [imageFile, setImageFile] = useState(null)
  const [fileKey, setFileKey] = useState(0)
  const [busy, setBusy] = useState(false)
  const [saved, setSaved] = useState(false)
  const [error, setError] = useState('')

  useEffect(() => {
    setAbout(migratePageFields({ ...DEFAULT_PAGES.about, ...pages.about }))
    setContact(migratePageFields({ ...DEFAULT_PAGES.contact, ...pages.contact }))
  }, [pages])

  function patchAbout(partial) {
    setAbout((prev) => {
      const next = { ...prev, ...partial }
      // keep legacy keys mirrored from BN for older consumers / API mirrors
      for (const key of ['eyebrow', 'title', 'lead', 'body']) {
        if (`${key}Bn` in partial) next[key] = partial[`${key}Bn`]
      }
      return next
    })
  }

  function patchContact(partial) {
    setContact((prev) => {
      const next = { ...prev, ...partial }
      for (const key of ['eyebrow', 'title', 'lead', 'address']) {
        if (`${key}Bn` in partial) next[key] = partial[`${key}Bn`]
      }
      return next
    })
  }

  async function submit(e) {
    e.preventDefault()
    setBusy(true)
    setError('')
    setSaved(false)
    try {
      const { featuresText, ...aboutRest } = about
      const aboutOut = migratePageFields({
        ...aboutRest,
        features: String(featuresText ?? (about.features || []).join('\n'))
          .split('\n')
          .map((item) => item.trim())
          .filter(Boolean),
      })
      const contactOut = migratePageFields(contact)
      await savePages({ about: aboutOut, contact: contactOut }, imageFile)
      setImageFile(null)
      setFileKey((k) => k + 1)
      setSaved(true)
    } catch (err) {
      setError(err.message || 'Could not save page.')
    } finally {
      setBusy(false)
    }
  }

  const preview = imageFile ? URL.createObjectURL(imageFile) : about.image
  const featuresText = about.featuresText ?? (about.features || []).join('\n')

  return (
    <form className="container hero-admin quote-form" onSubmit={submit}>
      {section === 'about' ? (
        <>
          <p className="lead">
            {t(
              'এবাউট পেজের ছবি ও লেখা। হোমের এবাউট ব্লকেও দেখাবে। ইংরেজি ফাঁকা থাকলে বাংলা দেখাবে।',
              'Change the About page photo and text. This also updates the About block on the home page. Blank English falls back to Bengali.',
            )}
          </p>
          {preview && <img className="admin-preview" src={preview} alt="" />}
          <label className="full">
            {t('এবাউট ছবি', 'About photo')}
            <input key={`about-${fileKey}`} type="file" accept="image/*" onChange={(e) => setImageFile(e.target.files?.[0] || null)} />
          </label>
          <BiField
            labelBn="ছোট লেবেল"
            labelEn="Small label"
            valueBn={about.eyebrowBn}
            valueEn={about.eyebrowEn}
            onBn={(v) => patchAbout({ eyebrowBn: v })}
            onEn={(v) => patchAbout({ eyebrowEn: v })}
          />
          <BiField
            labelBn="শিরোনাম"
            labelEn="Heading"
            valueBn={about.titleBn}
            valueEn={about.titleEn}
            onBn={(v) => patchAbout({ titleBn: v })}
            onEn={(v) => patchAbout({ titleEn: v })}
            required
          />
          <BiField
            labelBn="সংক্ষিপ্ত পরিচিতি"
            labelEn="Short intro"
            valueBn={about.leadBn}
            valueEn={about.leadEn}
            onBn={(v) => patchAbout({ leadBn: v })}
            onEn={(v) => patchAbout({ leadEn: v })}
            multi
            required
          />
          <BiField
            labelBn="বিস্তারিত"
            labelEn="About details"
            valueBn={about.bodyBn}
            valueEn={about.bodyEn}
            onBn={(v) => patchAbout({ bodyBn: v })}
            onEn={(v) => patchAbout({ bodyEn: v })}
            multi
          />
          <label className="full">
            {t('বৈশিষ্ট্য তালিকা (প্রতি লাইনে একটি)', 'Feature list (one line each)')}
            <span>
              <textarea rows="5" value={featuresText} onChange={(e) => setAbout({ ...about, featuresText: e.target.value })} />
            </span>
          </label>
        </>
      ) : (
        <>
          <p className="lead">
            {t(
              'কন্টাক্ট পেজের লেখা, ফোন, হোয়াটসঅ্যাপ, ইমেইল ও ঠিকানা। ইংরেজি ফাঁকা থাকলে বাংলা দেখাবে। সাইটের নাম Site settings-এ।',
              'Contact page text, phone, WhatsApp, email, and office address. Blank English falls back to Bengali. Site name is in Site settings.',
            )}
          </p>
          <BiField
            labelBn="ছোট লেবেল"
            labelEn="Small label"
            valueBn={contact.eyebrowBn}
            valueEn={contact.eyebrowEn}
            onBn={(v) => patchContact({ eyebrowBn: v })}
            onEn={(v) => patchContact({ eyebrowEn: v })}
          />
          <BiField
            labelBn="শিরোনাম"
            labelEn="Heading"
            valueBn={contact.titleBn}
            valueEn={contact.titleEn}
            onBn={(v) => patchContact({ titleBn: v })}
            onEn={(v) => patchContact({ titleEn: v })}
            required
          />
          <BiField
            labelBn="পরিচিতি লেখা"
            labelEn="Intro text"
            valueBn={contact.leadBn}
            valueEn={contact.leadEn}
            onBn={(v) => patchContact({ leadBn: v })}
            onEn={(v) => patchContact({ leadEn: v })}
            multi
            required
          />
          <label>
            {t('ফোন', 'Phone')}
            <span>
              <input required value={contact.phone || ''} onChange={(e) => patchContact({ phone: e.target.value })} />
            </span>
          </label>
          <label>
            WhatsApp
            <span>
              <input
                required
                value={contact.whatsapp || ''}
                onChange={(e) => patchContact({ whatsapp: e.target.value })}
                placeholder="8801XXXXXXXXX"
              />
            </span>
          </label>
          <label>
            {t('ইমেইল', 'Email')}
            <span>
              <input required value={contact.email || ''} onChange={(e) => patchContact({ email: e.target.value })} />
            </span>
          </label>
          <BiField
            labelBn="অফিসের ঠিকানা"
            labelEn="Office address"
            valueBn={contact.addressBn}
            valueEn={contact.addressEn}
            onBn={(v) => patchContact({ addressBn: v })}
            onEn={(v) => patchContact({ addressEn: v })}
            required
          />
        </>
      )}
      {error && <p className="form-error">{error}</p>}
      <button className="btn-orange" type="submit" disabled={busy}>
        {busy
          ? t('সংরক্ষণ হচ্ছে…', 'SAVING...')
          : saved
            ? t('পেজ সংরক্ষিত', 'PAGE SAVED')
            : section === 'about'
              ? t('এবাউট পেজ সংরক্ষণ', 'SAVE ABOUT PAGE')
              : t('কন্টাক্ট পেজ সংরক্ষণ', 'SAVE CONTACT PAGE')}
      </button>
    </form>
  )
}
