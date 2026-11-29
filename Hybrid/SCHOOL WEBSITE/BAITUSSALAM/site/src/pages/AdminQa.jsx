import { useEffect, useState } from 'react'
import { api } from '../lib/api.js'
import { useLang } from '../context/LanguageContext.jsx'

function formatTime(value, lang) {
  if (!value) return ''
  const date = new Date(String(value).replace(' ', 'T'))
  if (Number.isNaN(date.getTime())) return String(value)
  return date.toLocaleString(lang === 'bn' ? 'bn-BD' : 'en-GB')
}

const FILTERS = [
  { id: 'all', labelKey: 'admin.qaAll' },
  { id: 'pending', labelKey: 'admin.qaPending' },
  { id: 'answered', labelKey: 'admin.qaAnswered' },
  { id: 'published', labelKey: 'admin.qaPublished' },
]

export default function AdminQa({ onPendingChange }) {
  const { t, lang } = useLang()
  const [items, setItems] = useState([])
  const [pendingCount, setPendingCount] = useState(0)
  const [filter, setFilter] = useState('all')
  const [query, setQuery] = useState('')
  const [search, setSearch] = useState('')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const [openId, setOpenId] = useState(null)
  const [draft, setDraft] = useState({ answer: '', status: 'answered', answerer_name: '' })
  const [saving, setSaving] = useState(false)

  useEffect(() => {
    const timer = setTimeout(() => setSearch(query.trim()), 300)
    return () => clearTimeout(timer)
  }, [query])

  async function load() {
    setBusy(true)
    setError('')
    try {
      const data = await api.qaAdmin({ status: filter, q: search })
      setItems(Array.isArray(data.questions) ? data.questions : [])
      const count = Number(data.pendingCount || 0)
      setPendingCount(count)
      onPendingChange?.(count)
    } catch (err) {
      setError(err.message || t('admin.qaLoadError'))
    } finally {
      setBusy(false)
    }
  }

  useEffect(() => {
    load()
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [filter, search])

  function startEdit(item) {
    setOpenId(item.id)
    setDraft({
      answer: item.answer?.body || '',
      status: item.status === 'published' ? 'published' : item.answer ? 'answered' : 'pending',
      answerer_name: item.answer?.answerer_name || '',
    })
  }

  async function save(item, extra = {}) {
    setSaving(true)
    setError('')
    try {
      const payload = { ...draft, ...extra }
      const data = await api.qaSave(item.id, payload)
      const next = data.question
      setItems((prev) => prev.map((row) => (row.id === item.id ? next : row)))
      const count = Number(data.pendingCount ?? pendingCount)
      setPendingCount(count)
      onPendingChange?.(count)
      setDraft({
        answer: next.answer?.body || '',
        status: next.status,
        answerer_name: next.answer?.answerer_name || '',
      })
    } catch (err) {
      const msg =
        lang === 'bn'
          ? err.data?.messageBn || err.message || t('admin.qaLoadError')
          : err.data?.messageEn || err.message || t('admin.qaLoadError')
      setError(msg)
    } finally {
      setSaving(false)
    }
  }

  async function remove(item) {
    if (!window.confirm(t('admin.qaDeleteConfirm'))) return
    try {
      const data = await api.qaDelete(item.id)
      setItems((prev) => prev.filter((row) => row.id !== item.id))
      const count = Number(data.pendingCount ?? pendingCount)
      setPendingCount(count)
      onPendingChange?.(count)
      if (openId === item.id) setOpenId(null)
    } catch (err) {
      setError(err.message || t('admin.qaLoadError'))
    }
  }

  return (
    <div className="container qa-admin">
      <p className="lead">{t('admin.qaLead')}</p>
      {error ? <p className="form-error">{error}</p> : null}
      <div className="qa-admin-toolbar">
        <div className="qa-admin-filters" role="tablist">
          {FILTERS.map((item) => (
            <button
              key={item.id}
              type="button"
              className={filter === item.id ? 'is-active' : ''}
              onClick={() => setFilter(item.id)}
            >
              <span>{t(item.labelKey)}</span>
              {item.id === 'pending' && pendingCount > 0 ? <em className="admin-nav-badge">{pendingCount}</em> : null}
            </button>
          ))}
        </div>
        <input
          className="qa-admin-search"
          type="search"
          value={query}
          onChange={(e) => setQuery(e.target.value)}
          placeholder={t('admin.qaSearch')}
          aria-label={t('admin.qaSearch')}
        />
      </div>
      {busy && items.length === 0 ? <p className="lead">{t('admin.qaLoading')}</p> : null}
      {!busy && items.length === 0 ? <p className="lead">{t('admin.qaEmpty')}</p> : null}
      <div className="qa-admin-list">
        {items.map((item) => (
          <article key={item.id} className={`qa-admin-card is-${item.status}`}>
            <div className="qa-admin-card-head">
              <div>
                <h3>{item.title}</h3>
                <p>
                  {item.name}
                  {item.phone ? ` · ${item.phone}` : ''}
                  {item.email ? ` · ${item.email}` : ''}
                  {` · ${formatTime(item.created_at, lang)}`}
                </p>
              </div>
              <span className={`qa-status is-${item.status}`}>{t(`admin.qaStatus_${item.status}`)}</span>
            </div>
            {item.body ? <p className="qa-admin-question">{item.body}</p> : null}
            <div className="qa-admin-actions">
              <button type="button" className="btn-outline" onClick={() => (openId === item.id ? setOpenId(null) : startEdit(item))}>
                {openId === item.id ? t('admin.qaClose') : t('admin.qaWriteAnswer')}
              </button>
              {item.status !== 'published' && item.has_answer ? (
                <button type="button" className="btn-orange" disabled={saving} onClick={() => save(item, { answer: item.answer?.body || draft.answer, status: 'published' })}>
                  {t('admin.qaPublish')}
                </button>
              ) : null}
              {item.status === 'published' ? (
                <button type="button" className="btn-outline" disabled={saving} onClick={() => save(item, { answer: item.answer?.body || draft.answer, status: 'answered' })}>
                  {t('admin.qaUnpublish')}
                </button>
              ) : null}
              <button type="button" className="btn-del" onClick={() => remove(item)}>
                {t('admin.qaDelete')}
              </button>
            </div>
            {openId === item.id ? (
              <form
                className="qa-admin-editor"
                onSubmit={(e) => {
                  e.preventDefault()
                  save(item)
                }}
              >
                <label>
                  <span>{t('admin.qaAnswer')}</span>
                  <textarea
                    rows={8}
                    value={draft.answer}
                    onChange={(e) => setDraft((prev) => ({ ...prev, answer: e.target.value }))}
                  />
                </label>
                <div className="qa-form-grid">
                  <label>
                    <span>{t('admin.qaAnswerer')}</span>
                    <input
                      value={draft.answerer_name}
                      onChange={(e) => setDraft((prev) => ({ ...prev, answerer_name: e.target.value }))}
                    />
                  </label>
                  <label>
                    <span>{t('admin.qaStatus')}</span>
                    <select value={draft.status} onChange={(e) => setDraft((prev) => ({ ...prev, status: e.target.value }))}>
                      <option value="pending">{t('admin.qaStatus_pending')}</option>
                      <option value="answered">{t('admin.qaStatus_answered')}</option>
                      <option value="published">{t('admin.qaStatus_published')}</option>
                    </select>
                  </label>
                </div>
                <button type="submit" className="btn-orange" disabled={saving}>
                  {saving ? t('admin.qaSaving') : t('admin.qaSaveAnswer')}
                </button>
              </form>
            ) : item.answer ? (
              <div className="qa-admin-preview">{item.answer.body}</div>
            ) : null}
          </article>
        ))}
      </div>
    </div>
  )
}