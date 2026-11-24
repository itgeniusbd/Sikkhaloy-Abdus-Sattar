import { useEffect, useState } from 'react'
import { api } from '../lib/api.js'
import { useLang } from '../context/LanguageContext.jsx'
import { useCampusFeatures, DEFAULT_CAMPUS_FEATURES } from '../lib/campusFeatures.js'
import { CampusIcon, CampusIconPicker, CAMPUS_ICON_LABELS } from './CampusIcons.jsx'

const blank = () => ({ id: 'c' + Math.random().toString(36).slice(2, 10), icon: 'book', titleBn: '', titleEn: '', descBn: '', descEn: '', link: '' })

/** Admin → About → "ক্যাম্পাস জীবন কার্ড": add / edit / remove / reorder the home + about page campus cards. */
export default function CampusFeaturesSettings() {
  const { lang } = useLang()
  const t = (bn, en) => (lang === 'bn' ? bn : en)
  const { value, setValue, items, error: loadError, loaded } = useCampusFeatures()
  const [list, setList] = useState(items)
  const [head, setHead] = useState(value)
  useEffect(() => setHead(value), [value])
  const headField = (key, label, ph) => (
    <label key={key}>
      {label}
      <input maxLength="200" value={head[key] || ''} placeholder={ph || ''} onChange={(e) => setHead({ ...head, [key]: e.target.value })} />
    </label>
  )
  const [status, setStatus] = useState('')
  const [busy, setBusy] = useState(false)
  useEffect(() => setList(items), [items])

  const update = (i, key, value) => setList(list.map((it, j) => (j === i ? { ...it, [key]: value } : it)))
  const move = (i, d) => {
    const j = i + d
    if (j < 0 || j >= list.length) return
    const next = list.slice()
    ;[next[i], next[j]] = [next[j], next[i]]
    setList(next)
  }
  const remove = (i) => {
    if (!window.confirm(t('এই কার্ডটি মুছে ফেলবেন?', 'Remove this card?'))) return
    setList(list.filter((_, j) => j !== i))
  }

  async function save(e) {
    e.preventDefault()
    setBusy(true)
    setStatus('')
    try {
      const saved = await api.saveCampusFeatures({ items: list, eyebrowBn: head.eyebrowBn || '', eyebrowEn: head.eyebrowEn || '', titleBn: head.titleBn || '', titleEn: head.titleEn || '' })
      setValue({ ...DEFAULT_CAMPUS_FEATURES, ...saved, items: saved.items || [] })
      setStatus(
        (saved.items || []).length
          ? t('ক্যাম্পাস কার্ড সংরক্ষিত হয়েছে', 'Campus cards saved')
          : t('সব কার্ড মুছে ফেলা হয়েছে — হোম পেজে এই অংশটি আর দেখাবে না', 'All cards removed — the section is now hidden on the site'),
      )
    } catch (err) {
      setStatus(err.message)
    } finally {
      setBusy(false)
    }
  }

  async function resetDefaults() {
    if (!window.confirm(t('ডিফল্ট ৬টি কার্ড ফিরিয়ে আনবেন? আপনার পরিবর্তন মুছে যাবে।', 'Restore the 6 default cards? Your edits will be lost.'))) return
    setBusy(true)
    setStatus('')
    try {
      const saved = await api.saveCampusFeatures({ reset: true })
      setValue({ ...DEFAULT_CAMPUS_FEATURES, ...saved })
      setStatus(t('ডিফল্ট কার্ড ফিরিয়ে আনা হয়েছে', 'Default cards restored'))
    } catch (err) {
      setStatus(err.message)
    } finally {
      setBusy(false)
    }
  }

  return (
    <form id="campus-editor" className="container quote-form admin-form campus-settings" onSubmit={save} aria-label={t('ক্যাম্পাস জীবন কার্ড', 'Campus life cards')}>
      <h2 className="full campus-settings-title">🕌 {t('ক্যাম্পাস জীবন কার্ড', 'Campus life cards')}</h2>
      <p className="full">
        {t(
          'হোম পেজ ও "আমাদের সম্পর্কে" পাতার "ক্যাম্পাসে শিক্ষার্থীরা যা পায়" অংশের কার্ড। বাংলা ও ইংরেজি আলাদা লিখুন; ইংরেজি ফাঁকা থাকলে বাংলা দেখাবে। সব কার্ড মুছে সংরক্ষণ করলে অংশটি লুকিয়ে যাবে।',
          'Cards for the "What students get on campus" section on Home and About. Write Bengali and English separately; blank English falls back to Bengali. Removing every card and saving hides the section.',
        )}
      </p>
      <fieldset className="full campus-card-editor campus-head-editor">
        <legend>{t('অংশের শিরোনাম', 'Section heading')}</legend>
        <div className="campus-editor-grid">
          {headField('eyebrowBn', t('ছোট উপরের লেখা (বাংলা)', 'Small label above (Bengali)'), DEFAULT_CAMPUS_FEATURES.eyebrowBn)}
          {headField('eyebrowEn', t('ছোট উপরের লেখা (ইংরেজি)', 'Small label above (English)'), DEFAULT_CAMPUS_FEATURES.eyebrowEn)}
          {headField('titleBn', t('বড় শিরোনাম (বাংলা)', 'Main heading (Bengali)'), DEFAULT_CAMPUS_FEATURES.titleBn)}
          {headField('titleEn', t('বড় শিরোনাম (ইংরেজি)', 'Main heading (English)'), DEFAULT_CAMPUS_FEATURES.titleEn)}
        </div>
        <small>{t('ইংরেজি ফাঁকা রাখলে ইংরেজি সাইটেও বাংলা লেখা দেখাবে।', 'If English is blank, the Bengali text is shown on the English site.')}</small>
      </fieldset>
      <h3 className="full campus-cards-heading">{t('কার্ডসমূহ', 'Cards')} ({list.length})</h3>
      {list.map((it, i) => {
        return (
          <fieldset className="full campus-card-editor" key={it.id}>
            <legend>
              <CampusIcon name={it.icon} className="campus-editor-icon" /> {t('কার্ড', 'Card')} {i + 1}
            </legend>
            <div className="campus-editor-grid">
              <div className="campus-icon-field">
                <span className="campus-icon-field-label">{t('আইকন', 'Icon')}: <strong>{(CAMPUS_ICON_LABELS[it.icon] || CAMPUS_ICON_LABELS.book)[lang === 'bn' ? 0 : 1]}</strong></span>
                <CampusIconPicker value={it.icon} lang={lang} onChange={(key) => update(i, 'icon', key)} />
              </div>
              <label>
                {t('শিরোনাম (বাংলা)', 'Title (Bengali)')}
                <input maxLength="160" value={it.titleBn} onChange={(e) => update(i, 'titleBn', e.target.value)} />
              </label>
              <label>
                {t('শিরোনাম (ইংরেজি)', 'Title (English)')}
                <input maxLength="160" value={it.titleEn} onChange={(e) => update(i, 'titleEn', e.target.value)} />
              </label>
              <label>
                {t('বিবরণ (বাংলা)', 'Description (Bengali)')}
                <textarea rows="3" maxLength="800" value={it.descBn} onChange={(e) => update(i, 'descBn', e.target.value)} />
              </label>
              <label>
                {t('বিবরণ (ইংরেজি)', 'Description (English)')}
                <textarea rows="3" maxLength="800" value={it.descEn} onChange={(e) => update(i, 'descEn', e.target.value)} />
              </label>
              <label className="campus-link-field">
                {t('লিংক (ঐচ্ছিক, যেমন /about)', 'Link (optional, e.g. /about)')}
                <input maxLength="300" value={it.link || ''} onChange={(e) => update(i, 'link', e.target.value)} placeholder="/about" />
              </label>
            </div>
            <div className="campus-editor-preview" aria-label={t('প্রিভিউ', 'Preview')}>
              <small>{t('প্রিভিউ', 'Preview')}</small>
              <article className="service-card">
                <span className="svc-icon-wrap"><CampusIcon name={it.icon} className="svc-icon" /></span>
                <div>
                  <h3>{(lang === 'bn' ? it.titleBn || it.titleEn : it.titleEn || it.titleBn) || t('শিরোনাম', 'Title')}</h3>
                  <p>{lang === 'bn' ? it.descBn || it.descEn : it.descEn || it.descBn}</p>
                </div>
              </article>
            </div>
            <div className="campus-editor-actions">
              <button type="button" className="btn-outline" onClick={() => move(i, -1)} disabled={i === 0}>↑ {t('উপরে', 'Up')}</button>
              <button type="button" className="btn-outline" onClick={() => move(i, 1)} disabled={i === list.length - 1}>↓ {t('নিচে', 'Down')}</button>
              <button type="button" className="btn-outline campus-remove" onClick={() => remove(i)}>{t('মুছুন', 'Remove')}</button>
            </div>
          </fieldset>
        )
      })}
      {!list.length && <p className="full donation-empty">{t('কোনো কার্ড নেই — সাইটে অংশটি লুকানো থাকবে।', 'No cards — the section is hidden on the site.')}</p>}
      <div className="full campus-editor-actions">
        <button type="button" className="btn-outline" onClick={() => setList([...list, blank()])} disabled={list.length >= 24}>+ {t('নতুন কার্ড যোগ করুন', 'Add card')}</button>
        <button type="button" className="btn-outline" onClick={resetDefaults} disabled={busy}>{t('ডিফল্ট কার্ড ফিরিয়ে আনুন', 'Restore default cards')}</button>
      </div>
      {(loadError || status) && <p className="full" role="status">{status || loadError}</p>}
      <button className="btn-orange full" disabled={busy || !loaded}>{busy ? t('সংরক্ষণ হচ্ছে…', 'Saving…') : t('ক্যাম্পাস কার্ড সংরক্ষণ', 'Save campus cards')}</button>
    </form>
  )
}
