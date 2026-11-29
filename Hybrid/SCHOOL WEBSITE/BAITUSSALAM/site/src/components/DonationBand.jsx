import { useEffect, useState } from 'react'
import { Link, useNavigate, useSearchParams } from 'react-router-dom'
import { api } from '../lib/api.js'
import { useLang } from '../context/LanguageContext.jsx'

const METHODS = [
  { id: 'bkash', bn: 'বিকাশ', en: 'bKash' },
  { id: 'nagad', bn: 'নগদ', en: 'Nagad' },
  { id: 'rocket', bn: 'রকেট', en: 'Rocket' },
  { id: 'bank', bn: 'ব্যাংক', en: 'Bank transfer' },
  { id: 'other', bn: 'অন্যান্য', en: 'Other' },
]

function methodLabel(id, lang) {
  const m = METHODS.find((x) => x.id === id)
  if (!m) return id
  return lang === 'bn' ? m.bn : m.en
}

function DonationModal({ open, title, body, summary, onClose, error }) {
  if (!open) return null
  return (
    <div className="donation-modal-backdrop" role="presentation" onClick={onClose}>
      <div className="donation-modal" role="dialog" aria-modal="true" aria-labelledby="donation-modal-title" onClick={(e) => e.stopPropagation()}>
        <h2 id="donation-modal-title">{title}</h2>
        <p className="donation-modal-body">{body}</p>
        {summary ? (
          <dl className="donation-modal-summary">
            {summary.map(([k, v]) =>
              v ? (
                <div key={k}>
                  <dt>{k}</dt>
                  <dd>{v}</dd>
                </div>
              ) : null,
            )}
          </dl>
        ) : null}
        {error ? <p className="form-error">{error}</p> : null}
        <button type="button" className="btn-orange" onClick={onClose}>
          OK
        </button>
      </div>
    </div>
  )
}

/** Home band (mode=band) navigates to /donate with prefills. Full form (mode=form) submits with required tx ID. */
export default function DonationBand({ mode = 'band' }) {
  const { t, lang } = useLang()
  const navigate = useNavigate()
  const [searchParams] = useSearchParams()
  const [categories, setCategories] = useState([])
  const [accountsCount, setAccountsCount] = useState(0)
  const [categoryId, setCategoryId] = useState('')
  const [contact, setContact] = useState('')
  const [amount, setAmount] = useState('')
  const [donorName, setDonorName] = useState('')
  const [note, setNote] = useState('')
  const [paymentMethod, setPaymentMethod] = useState('bkash')
  const [senderNumber, setSenderNumber] = useState('')
  const [transactionId, setTransactionId] = useState('')
  const [accountId, setAccountId] = useState('')
  const [accounts, setAccounts] = useState([])
  const [busy, setBusy] = useState(false)
  const [fieldError, setFieldError] = useState('')
  const [modal, setModal] = useState({ open: false, title: '', body: '', summary: null, error: '' })

  useEffect(() => {
    let alive = true
    api
      .donationsPublic()
      .then((data) => {
        if (!alive) return
        const cats = (data.categories || []).filter((c) => c.active !== false)
        setCategories(cats)
        setAccounts(data.accounts || [])
        setAccountsCount((data.accounts || []).length)
      })
      .catch(() => {
        if (alive) setCategories([])
      })
    return () => {
      alive = false
    }
  }, [])

  // Prefill from query when opening /donate from home band
  useEffect(() => {
    if (mode !== 'form') return
    const fund = searchParams.get('fund') || searchParams.get('categoryId') || ''
    const c = searchParams.get('contact') || ''
    const a = searchParams.get('amount') || ''
    if (fund) setCategoryId(String(fund))
    if (c) setContact(c)
    if (a) setAmount(a.replace(/[^0-9.]/g, ''))
  }, [mode, searchParams])

  function label(cat) {
    return lang === 'bn' ? cat.nameBn || cat.nameEn : cat.nameEn || cat.nameBn
  }

  function buildDonateUrl() {
    const q = new URLSearchParams()
    if (categoryId) q.set('fund', categoryId)
    if (contact.trim()) q.set('contact', contact.trim())
    if (amount.trim()) q.set('amount', amount.trim())
    const qs = q.toString()
    return qs ? `/donate?${qs}` : '/donate'
  }

  function onBandContinue(e) {
    e.preventDefault()
    setFieldError('')
    if (!amount.trim() || Number(amount) < 1) {
      setFieldError(lang === 'bn' ? 'দানের পরিমাণ লিখুন' : 'Please enter the donation amount')
      return
    }
    if (!contact.trim()) {
      setFieldError(lang === 'bn' ? 'ফোন বা ইমেইল দিন' : 'Please enter a phone or email')
      return
    }
    if (categories.length > 0 && !categoryId) {
      setFieldError(lang === 'bn' ? 'দান তহবিল বেছে নিন' : 'Please select a donation fund')
      return
    }
    navigate(buildDonateUrl())
  }

  async function onSubmit(e) {
    e.preventDefault()
    setBusy(true)
    setFieldError('')
    const tx = transactionId.trim()
    if (!tx) {
      setFieldError(lang === 'bn' ? 'ট্রানজেকশন আইডি দিন' : 'Please enter the transaction ID')
      setBusy(false)
      return
    }
    if (!/^[A-Za-z0-9][A-Za-z0-9\-_\ /. ]{2,79}$/.test(tx)) {
      setFieldError(lang === 'bn' ? 'ট্রানজেকশন আইডি সঠিক নয়' : 'Transaction ID looks invalid')
      setBusy(false)
      return
    }
    if (!senderNumber.trim()) {
      setFieldError(lang === 'bn' ? 'প্রেরকের নম্বর দিন' : 'Please enter the sender number')
      setBusy(false)
      return
    }
    try {
      const res = await api.submitDonation({
        categoryId: categoryId ? Number(categoryId) : 0,
        accountId: accountId ? Number(accountId) : 0,
        contact: contact.trim(),
        amount: Number(amount),
        donorName: donorName.trim(),
        note: note.trim(),
        paymentMethod,
        senderNumber: senderNumber.trim(),
        transactionId: tx,
      })
      const fundName =
        lang === 'bn'
          ? res.categoryNameBn || res.categoryNameEn || label(categories.find((c) => String(c.id) === String(categoryId)) || {})
          : res.categoryNameEn || res.categoryNameBn || label(categories.find((c) => String(c.id) === String(categoryId)) || {})
      setModal({
        open: true,
        title: lang === 'bn' ? 'ধন্যবাদ! আপনার দানের তথ্য পেয়েছি' : 'Thank you! We received your donation details',
        body:
          lang === 'bn'
            ? 'আমরা ট্রানজেকশন যাচাই করে নিশ্চিত করব। জাযাকাল্লাহু খাইরান।'
            : 'We will verify the transaction and confirm. JazakAllahu khairan.',
        summary: [
          [lang === 'bn' ? 'তহবিল' : 'Fund', fundName || '—'],
          [lang === 'bn' ? 'পরিমাণ' : 'Amount', `${res.amount ?? amount} BDT`],
          [lang === 'bn' ? 'পদ্ধতি' : 'Method', methodLabel(res.paymentMethod || paymentMethod, lang)],
          [lang === 'bn' ? 'ট্রানজেকশন আইডি' : 'Transaction ID', res.transactionId || tx],
          [lang === 'bn' ? 'রেফারেন্স' : 'Reference', res.reference || ''],
        ],
        error: '',
      })
      setAmount('')
      setContact('')
      setDonorName('')
      setNote('')
      setSenderNumber('')
      setTransactionId('')
      setAccountId('')
    } catch (err) {
      const code = err?.code || ''
      const data = err?.data || {}
      const msgBn = data.messageBn || (code === 'tx_duplicate' ? 'এই ট্রানজেকশন আইডি ইতোমধ্যে জমা হয়েছে।' : '')
      const msgEn =
        data.messageEn ||
        (code === 'tx_duplicate' ? 'This transaction ID was already submitted.' : '') ||
        err.message ||
        t('donation.failed')
      const friendly = lang === 'bn' ? msgBn || msgEn : msgEn || msgBn
      if (code === 'tx_duplicate' || code === 'tx_required') {
        setFieldError(friendly)
        if (code === 'tx_duplicate') {
          setModal({
            open: true,
            title: lang === 'bn' ? 'ইতোমধ্যে জমা হয়েছে' : 'Already submitted',
            body: friendly,
            summary: data.reference ? [[lang === 'bn' ? 'রেফারেন্স' : 'Reference', data.reference]] : null,
            error: '',
          })
        }
      } else {
        setModal({
          open: true,
          title: lang === 'bn' ? 'জমা দেওয়া যায়নি' : 'Could not submit',
          body: friendly,
          summary: null,
          error: '',
        })
      }
    } finally {
      setBusy(false)
    }
  }

  // Improve api error shape: request() only throws Error(message). Patch via wrapping:
  // We re-throw with data in submitDonation caller by enhancing api below — for now parse message.

  const formBand = (
    <form className="donation-band-form" onSubmit={onBandContinue} autoComplete="off">
      <label className="donation-field">
        <span className="donation-field-label">{t('donation.fund')}</span>
        <select value={categoryId} onChange={(e) => setCategoryId(e.target.value)} required={categories.length > 0}>
          <option value="">{t('donation.selectFund')}</option>
          {categories.map((c) => (
            <option key={c.id} value={c.id}>
              {label(c)}
            </option>
          ))}
        </select>
      </label>
      <label className="donation-field">
        <span className="donation-field-label">{t('donation.contact')}</span>
        <input
          required
          type="text"
          value={contact}
          onChange={(e) => setContact(e.target.value)}
          placeholder={t('donation.contactPh')}
          autoComplete="off"
          name="donation-contact"
          data-lpignore="true"
          data-1p-ignore="true"
          data-bwignore="true"
          data-form-type="other"
        />
      </label>
      <label className="donation-field">
        <span className="donation-field-label">{t('donation.amount')}</span>
        <input
          required
          type="text"
          inputMode="numeric"
          value={amount}
          onChange={(e) => setAmount(e.target.value.replace(/[^0-9.]/g, ''))}
          placeholder={t('donation.amountPh')}
          autoComplete="off"
          name="donation-amount"
          data-lpignore="true"
          data-1p-ignore="true"
          data-bwignore="true"
          data-form-type="other"
        />
      </label>
      <div className="donation-field donation-field-action">
        <span className="donation-field-label donation-field-label-spacer" aria-hidden="true">
          &nbsp;
        </span>
        <button className="btn-orange" type="submit" disabled={categories.length === 0 && accountsCount === 0}>
          {t('donation.donate')}
        </button>
      </div>
      {fieldError ? <p className="form-error donation-form-status">{fieldError}</p> : null}
    </form>
  )

  const formPage = (
    <form className="donation-page-form quote-form" onSubmit={onSubmit} noValidate>
      <label className="donation-field">
        <span className="donation-field-label">{t('donation.fund')}</span>
        <select value={categoryId} onChange={(e) => setCategoryId(e.target.value)} required={categories.length > 0}>
          <option value="">{t('donation.selectFund')}</option>
          {categories.map((c) => (
            <option key={c.id} value={c.id}>
              {label(c)}
            </option>
          ))}
        </select>
      </label>
      <label className="donation-field">
        <span className="donation-field-label">{t('donation.donorName')}</span>
        <input value={donorName} onChange={(e) => setDonorName(e.target.value)} autoComplete="name" />
      </label>
      <label className="donation-field">
        <span className="donation-field-label">{t('donation.contact')}</span>
        <input required type="text" value={contact} onChange={(e) => setContact(e.target.value)} placeholder={t('donation.contactPh')} autoComplete="tel" />
      </label>
      <label className="donation-field">
        <span className="donation-field-label">{t('donation.amount')}</span>
        <input
          required
          type="text"
          inputMode="numeric"
          value={amount}
          onChange={(e) => setAmount(e.target.value.replace(/[^0-9.]/g, ''))}
          placeholder={t('donation.amountPh')}
          autoComplete="off"
        />
      </label>
      <label className="donation-field">
        <span className="donation-field-label">{t('donation.paymentMethod')}</span>
        <select required value={paymentMethod} onChange={(e) => setPaymentMethod(e.target.value)}>
          {METHODS.map((m) => (
            <option key={m.id} value={m.id}>
              {lang === 'bn' ? m.bn : m.en}
            </option>
          ))}
        </select>
      </label>
      <label className="donation-field">
        <span className="donation-field-label">{t('donation.senderNumber')}</span>
        <input required type="text" value={senderNumber} onChange={(e) => setSenderNumber(e.target.value)} placeholder="01XXXXXXXXX" autoComplete="tel" />
      </label>
      <label className="donation-field">
        <span className="donation-field-label">{t('donation.transactionId')}</span>
        <input
          required
          type="text"
          value={transactionId}
          onChange={(e) => setTransactionId(e.target.value)}
          placeholder={lang === 'bn' ? 'ট্রানজেকশন আইডি' : 'Transaction ID'}
          autoComplete="off"
        />
      </label>
      {accounts.length > 0 ? (
        <label className="donation-field">
          <span className="donation-field-label">{t('donation.accountUsed')}</span>
          <select value={accountId} onChange={(e) => setAccountId(e.target.value)}>
            <option value="">{lang === 'bn' ? 'ঐচ্ছিক' : 'Optional'}</option>
            {accounts.map((a) => (
              <option key={a.id} value={a.id}>
                {(lang === 'bn' ? a.labelBn || a.labelEn : a.labelEn || a.labelBn) || a.provider || a.accountNumber}
              </option>
            ))}
          </select>
        </label>
      ) : null}
      <label className="donation-field full">
        <span className="donation-field-label">{t('donation.note')}</span>
        <textarea rows="2" value={note} onChange={(e) => setNote(e.target.value)} />
      </label>
      <div className="donation-field donation-field-action">
        <button className="btn-orange" type="submit" disabled={busy}>
          {busy ? t('donation.sending') : t('donation.submitProof')}
        </button>
      </div>
      {fieldError ? <p className="form-error donation-form-status">{fieldError}</p> : null}
    </form>
  )

  if (mode === 'form') {
    return (
      <div className="donation-page-form-wrap">
        <h2 className="section-title" style={{ fontSize: 24 }}>
          {t('donation.submitProof')}
        </h2>
        <p className="lead">{t('donation.submitHint')}</p>
        {formPage}
        <DonationModal
          open={modal.open}
          title={modal.title}
          body={modal.body}
          summary={modal.summary}
          error={modal.error}
          onClose={() => setModal((m) => ({ ...m, open: false }))}
        />
      </div>
    )
  }

  return (
    <section className="donation-band" aria-label={t('donation.title')}>
      <div className="container donation-band-inner">
        <div>
          <h2>{t('donation.bandTitle')}</h2>
          <p>{t('donation.bandLead')}</p>
        </div>
        {formBand}
        <div className="donation-band-extra">
          {categories.length === 0 ? <span>{t('donation.noFundsYet')}</span> : null}
          <Link to="/donate">{t('donation.detailsLink')}</Link>
        </div>
      </div>
    </section>
  )
}
