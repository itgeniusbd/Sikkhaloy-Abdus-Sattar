import { useEffect, useState } from 'react'
import { useApp } from '../context/AppContext.jsx'
import { useLang } from '../context/LanguageContext.jsx'
import { api, mediaUrl } from '../lib/api.js'

const PLAY_URL_RE = /^https?:\/\/[^\s<>"']+$/i

export default function SiteIdentitySettings() {
  const { saveSiteIdentity, isSuperAdmin } = useApp()
  const { lang } = useLang()
  const [form, setForm] = useState({})
  const [logo, setLogo] = useState(null)
  const [logoWide, setLogoWide] = useState(null)
  const [status, setStatus] = useState('')
  const [busy, setBusy] = useState(false)

  useEffect(() => {
    api.siteIdentity().then(setForm).catch((e) => setStatus(e.message))
  }, [])

  if (!isSuperAdmin) return null

  const bn = lang === 'bn'
  const labels = {
    site_name: ['প্রতিষ্ঠানের নাম (আবশ্যক)', 'Institution name (required)'],
    site_name_bn: ['প্রতিষ্ঠানের নাম (বাংলা)', 'Institution name (Bengali)'],
    site_name_en: ['প্রতিষ্ঠানের নাম (ইংরেজি)', 'Institution name (English)'],
    site_dialog: ['সংক্ষিপ্ত পরিচয় / স্লোগান', 'Short introduction / motto'],
    phone2: ['দ্বিতীয় ফোন (ঐচ্ছিক)', 'Second phone (optional)'],
  }

  async function onSubmit(e) {
    e.preventDefault()
    const play = String(form.play_store_url || '').trim()
    if (play && !PLAY_URL_RE.test(play)) {
      setStatus(bn ? 'প্লে স্টোর লিংক একটি বৈধ http বা https ঠিকানা হতে হবে।' : 'The Play Store link must be a valid http or https URL.')
      return
    }
    setBusy(true)
    try {
      const body = new FormData()
      body.append('identity', JSON.stringify({ ...form, play_store_url: play }))
      if (logo) body.append('logo', logo)
      if (logoWide) body.append('logo_wide', logoWide)
      setForm(await saveSiteIdentity(body))
      setLogo(null)
      setLogoWide(null)
      setStatus(bn ? 'প্রতিষ্ঠানের পরিচয় সংরক্ষিত' : 'Institution identity saved')
    } catch (err) {
      setStatus(err.message)
    } finally {
      setBusy(false)
    }
  }

  return (
    <form className="container quote-form admin-form" onSubmit={onSubmit}>
      <h2 className="full">{bn ? 'প্রতিষ্ঠানের নিজস্ব পরিচয় ও লোগো' : 'Institution identity and logo'}</h2>
      {Object.entries(labels).map(([k, label]) => (
        <label className="full" key={k}>
          {label[bn ? 0 : 1]}
          <input
            required={k === 'site_name'}
            maxLength="1000"
            value={form[k] || ''}
            onChange={(e) => setForm({ ...form, [k]: e.target.value })}
          />
        </label>
      ))}
      {form.site_logo ? <img className="admin-preview" src={mediaUrl(form.site_logo)} alt="" /> : null}
      <label className="full">
        {bn ? 'ছোট লোগো আপলোড (মোবাইল হেডার, ফুটার ও আইকন)' : 'Upload small logo (mobile header, footer and icon)'}
        <input type="file" accept="image/jpeg,image/png,image/webp,image/gif" onChange={(e) => setLogo(e.target.files?.[0] || null)} />
      </label>
      {form.site_logo_wide ? (
        <img className="admin-preview admin-preview-wide" src={mediaUrl(form.site_logo_wide)} alt="" />
      ) : null}
      <label className="full">
        {bn ? 'চওড়া লোগো আপলোড (ডেস্কটপ ও ট্যাবলেট হেডার)' : 'Upload wide logo (desktop and tablet header)'}
        <input type="file" accept="image/jpeg,image/png,image/webp,image/gif" onChange={(e) => setLogoWide(e.target.files?.[0] || null)} />
      </label>
      <p className="full">
        {bn
          ? 'ডেস্কটপ ও ট্যাবলেটে চওড়া লোগো দেখাবে এবং পাশের নাম লুকিয়ে যাবে, কারণ নাম লোগোর ভিতরেই থাকে। মোবাইলে ছোট লোগো ও নাম আগের মতো পাশাপাশি থাকবে।'
          : 'On desktop and tablet the wide logo is shown and the text name is hidden, because the name is already in the artwork. On mobile the small crest stays beside the text name.'}
      </p>
      <label className="full">
        {bn ? 'Play Store অ্যাপ লিংক' : 'Play Store app link'}
        <input
          type="url"
          inputMode="url"
          maxLength="1000"
          placeholder="https://play.google.com/store/apps/details?id=..."
          value={form.play_store_url || ''}
          onChange={(e) => setForm({ ...form, play_store_url: e.target.value })}
        />
      </label>
      <p className="full">
        {bn
          ? 'ফলাফল পেজের প্লে স্টোর বাটন এই লিংক ব্যবহার করবে। ফাঁকা রাখলে বাটনটা লুকিয়ে যাবে। পরে নিজের অ্যাপ আপলোড করে এখানে নতুন লিংক বসাতে পারবেন।'
          : 'The results page Play Store badge uses this link. Leave it empty to hide the badge. You can replace it later with your own app link.'}
      </p>
      <p className="full" role="status">{status}</p>
      <button className="btn-orange full" disabled={busy}>
        {bn ? 'পরিচয় ও লোগো সংরক্ষণ' : 'Save identity and logo'}
      </button>
    </form>
  )
}
