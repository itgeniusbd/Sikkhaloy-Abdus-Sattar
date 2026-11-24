import { useEffect, useMemo, useState } from 'react'
import { useSearchParams } from 'react-router-dom'
import { api } from '../lib/api.js'
import { useLang } from '../context/LanguageContext.jsx'
import { IconArrow, IconClose, IconQuestion, IconSearch } from '../components/Icons.jsx'

function formatDate(value, lang) {
  if (!value) return ''
  const date = new Date(String(value).replace(' ', 'T'))
  if (Number.isNaN(date.getTime())) return String(value)
  return date.toLocaleDateString(lang === 'bn' ? 'bn-BD' : 'en-GB', {
    day: 'numeric',
    month: 'long',
    year: 'numeric',
  })
}

function emptyForm() {
  return { name: '', phone: '', email: '', title: '', body: '', website: '' }
}

export default function Qa() {
  const { t, lang } = useLang()
  const [params, setParams] = useSearchParams()
  const [items, setItems] = useState([])
  const [total, setTotal] = useState(0)
  const [pages, setPages] = useState(1)
  const [page, setPage] = useState(1)
  const [query, setQuery] = useState('')
  const [search, setSearch] = useState('')
  const [busy, setBusy] = useState(true)
  const [error, setError] = useState('')
  const [open, setOpen] = useState(params.get('ask') === '1')
  const [form, setForm] = useState(emptyForm)
  const [sending, setSending] = useState(false)
  const [formError, setFormError] = useState('')
  const [success, setSuccess] = useState('')

  useEffect(() => {
    if (params.get('ask') === '1') setOpen(true)
  }, [params])

  useEffect(() => {
    const timer = setTimeout(() => {
      setSearch(query.trim())
      setPage(1)
    }, 300)
    return () => clearTimeout(timer)
  }, [query])

  useEffect(() => {
    const control = new AbortController()
    setBusy(true)
    setError('')
    api
      .qaPublic({ q: search, page, per: 8 }, control.signal)
      .then((data) => {
        setItems(Array.isArray(data.questions) ? data.questions : [])
        setTotal(Number(data.total || 0))
        setPages(Math.max(1, Number(data.pages || 1)))
      })
      .catch((err) => {
        if (err.name === 'AbortError') return
        setError(err.message || t('pages.qaLoadError'))
        setItems([])
      })
      .finally(() => setBusy(false))
    return () => control.abort()
  }, [search, page, t])

  function closeForm() {
    setOpen(false)
    setFormError('')
    if (params.get('ask')) {
      const next = new URLSearchParams(params)
      next.delete('ask')
      setParams(next, { replace: true })
    }
  }

  function openForm() {
    setOpen(true)
    setSuccess('')
    setFormError('')
  }

  async function submit(e) {
    e.preventDefault()
    setSending(true)
    setFormError('')
    setSuccess('')
    try {
      const data = await api.qaSubmit(form)
      setSuccess(lang === 'bn' ? data.messageBn || t('pages.qaSuccess') : data.messageEn || t('pages.qaSuccess'))
      setForm(emptyForm())
    } catch (err) {
      const msg =
        lang === 'bn'
          ? err.data?.messageBn || err.message || t('pages.qaSubmitError')
          : err.data?.messageEn || err.message || t('pages.qaSubmitError')
      setFormError(msg)
    } finally {
      setSending(false)
    }
  }

  const range = useMemo(() => {
    if (!total) return ''
    const start = (page - 1) * 8 + 1
    const end = Math.min(page * 8, total)
    return t('pages.qaRange', { start, end, total })
  }, [page, total, t])

  return (
    <section className="page-pad qa-page">
      <div className="container">
        <div className="qa-hero">
          <div className="qa-hero-copy">
            <p className="eyebrow">{t('pages.qaEyebrow')}</p>
            <h1 className="page-title">{t('pages.qaTitle')}</h1>
            <p className="lead">{t('pages.qaLead')}</p>
          </div>
          <button type="button" className="btn-orange qa-ask-btn" onClick={openForm}>
            <IconQuestion />
            <span>{t('pages.qaAsk')}</span>
          </button>
        </div>

        {success ? (
          <div className="qa-success" role="status">
            <IconQuestion />
            <p>{success}</p>
          </div>
        ) : null}

        <div className="qa-toolbar">
          <label className="qa-search">
            <IconSearch />
            <input
              type="search"
              value={query}
              onChange={(e) => setQuery(e.target.value)}
              placeholder={t('pages.qaSearch')}
              aria-label={t('pages.qaSearch')}
            />
          </label>
          {range ? <p className="qa-range">{range}</p> : null}
        </div>

        {error ? <p className="form-error">{error}</p> : null}
        {busy && items.length === 0 ? <p className="lead">{t('pages.qaLoading')}</p> : null}
        {!busy && items.length === 0 ? <p className="lead">{t('pages.qaEmpty')}</p> : null}

        <div className="qa-list">
          {items.map((item) => (
            <QaCard key={item.id} item={item} lang={lang} t={t} />
          ))}
        </div>

        {pages > 1 ? (
          <div className="qa-pager">
            <button type="button" className="btn-outline" disabled={page <= 1} onClick={() => setPage((p) => Math.max(1, p - 1))}>
              <IconArrow />
              <span>{t('pages.qaPrev')}</span>
            </button>
            <span>
              {t('pages.qaPage')} {page} / {pages}
            </span>
            <button type="button" className="btn-outline" disabled={page >= pages} onClick={() => setPage((p) => Math.min(pages, p + 1))}>
              <span>{t('pages.qaNext')}</span>
              <IconArrow />
            </button>
          </div>
        ) : null}
      </div>

      {open ? (
        <div className="adm-modal-backdrop qa-modal-backdrop" onClick={closeForm} role="presentation">
          <div
            className="adm-modal qa-modal"
            role="dialog"
            aria-labelledby="qa-form-title"
            onClick={(e) => e.stopPropagation()}
          >
            <div className="adm-modal-head">
              <div>
                <h2 id="qa-form-title">{t('pages.qaAsk')}</h2>
                <small>{t('pages.qaFormLead')}</small>
              </div>
              <button type="button" className="admin-sidebar-close" onClick={closeForm} aria-label={t('pages.qaClose')}>
                <IconClose />
              </button>
            </div>
            {formError ? <p className="form-error">{formError}</p> : null}
            {success ? <p className="qa-success is-inline">{success}</p> : null}
            <form className="qa-form" onSubmit={submit}>
              <label className="qa-hp" aria-hidden="true">
                <span>Website</span>
                <input
                  tabIndex={-1}
                  autoComplete="off"
                  value={form.website}
                  onChange={(e) => setForm((prev) => ({ ...prev, website: e.target.value }))}
                />
              </label>
              <label>
                <span>{t('pages.qaName')}</span>
                <input required value={form.name} onChange={(e) => setForm((prev) => ({ ...prev, name: e.target.value }))} />
              </label>
              <div className="qa-form-grid">
                <label>
                  <span>
                    {t('pages.qaPhone')} <em>{t('pages.qaOptional')}</em>
                  </span>
                  <input value={form.phone} onChange={(e) => setForm((prev) => ({ ...prev, phone: e.target.value }))} />
                </label>
                <label>
                  <span>
                    {t('pages.qaEmail')} <em>{t('pages.qaOptional')}</em>
                  </span>
                  <input type="email" value={form.email} onChange={(e) => setForm((prev) => ({ ...prev, email: e.target.value }))} />
                </label>
              </div>
              <label>
                <span>{t('pages.qaQuestionTitle')}</span>
                <input required value={form.title} onChange={(e) => setForm((prev) => ({ ...prev, title: e.target.value }))} />
              </label>
              <label>
                <span>{t('pages.qaDetails')}</span>
                <textarea required rows={6} value={form.body} onChange={(e) => setForm((prev) => ({ ...prev, body: e.target.value }))} />
              </label>
              <div className="qa-form-actions">
                <button type="button" className="btn-outline" onClick={closeForm}>
                  {t('pages.qaClose')}
                </button>
                <button type="submit" className="btn-orange" disabled={sending}>
                  <IconQuestion />
                  <span>{sending ? t('pages.qaSubmitting') : t('pages.qaSubmit')}</span>
                </button>
              </div>
            </form>
          </div>
        </div>
      ) : null}
    </section>
  )
}

function QaCard({ item, lang, t }) {
  const long = String(item.answer?.body || '').length > 420
  const [open, setOpen] = useState(!long)

  return (
    <article className="qa-card">
      <header className="qa-card-head">
        <h2>{item.title}</h2>
        <p className="qa-meta">
          <IconQuestion />
          <span>
            {item.name} · {formatDate(item.created_at, lang)}
          </span>
        </p>
        {item.body ? <p className="qa-question-body">{item.body}</p> : null}
      </header>
      {item.answer ? (
        <div className={`qa-answer ${open ? 'is-open' : 'is-collapsed'}`}>
          <p className="qa-answer-label">
            <IconQuestion />
            <span>
              {t('pages.qaAnsweredBy')} {item.answer.answerer_name} · {formatDate(item.answer.created_at, lang)}
            </span>
          </p>
          <div className="qa-answer-body">{item.answer.body}</div>
          {long ? (
            <button type="button" className="qa-more" onClick={() => setOpen((v) => !v)}>
              {open ? t('pages.qaShowLess') : t('pages.qaShowMore')}
            </button>
          ) : null}
        </div>
      ) : null}
    </article>
  )
}