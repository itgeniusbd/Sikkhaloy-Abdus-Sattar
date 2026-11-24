import { useEffect, useRef, useState } from 'react'
import { ACCESS_PAGES } from '../lib/adminAccess.js'
import { api } from '../lib/api.js'
import { useLang } from '../context/LanguageContext.jsx'

const emptyForm = { username: '', displayName: '', designation: '', password: '', active: true, permissions: ['admissions'] }

const GROUPS = [
  { id: 'content', bn: 'ওয়েবসাইট কনটেন্ট', en: 'Website content', pages: ['menus', 'slider', 'about', 'blog', 'footer', 'contact', 'socials'] },
  { id: 'people', bn: 'ভর্তি ও যোগাযোগ', en: 'Admissions & messages', pages: ['admissions', 'messages', 'subscribers', 'career', 'qa'] },
  { id: 'finance', bn: 'দান', en: 'Donations', pages: ['donations'] },
]
const PAGES = ACCESS_PAGES.filter((p) => p.id !== 'profile')
const ALL_IDS = PAGES.map((p) => p.id)

export default function AdminUsers() {
  const { t, lang } = useLang()
  const L = (bn, en) => (lang === 'bn' ? bn : en)
  const [users, setUsers] = useState([])
  const [form, setForm] = useState(emptyForm)
  const [editingId, setEditingId] = useState(0)
  const [showPass, setShowPass] = useState(false)
  const [error, setError] = useState('')
  const [notice, setNotice] = useState('')
  const [busy, setBusy] = useState(false)
  const formRef = useRef(null)

  async function load() {
    try {
      const data = await api.users()
      setUsers(data.users || [])
    } catch (err) {
      setError(err.message || t('admin.usersLoadError'))
    }
  }
  useEffect(() => { load() }, [])

  const pageLabel = (id) => { const p = ACCESS_PAGES.find((x) => x.id === id); return p ? t(p.labelKey) : id }
  const togglePerm = (id) => setForm((prev) => ({ ...prev, permissions: prev.permissions.includes(id) ? prev.permissions.filter((x) => x !== id) : [...prev.permissions, id] }))
  const setGroup = (ids, on) => setForm((prev) => ({ ...prev, permissions: on ? [...new Set([...prev.permissions, ...ids])] : prev.permissions.filter((x) => !ids.includes(x)) }))

  function startEdit(user) {
    setEditingId(user.id)
    setForm({ username: user.username, displayName: user.displayName || '', designation: user.designation || '', password: '', active: user.active !== false, permissions: user.permissions || [] })
    setShowPass(false)
    setNotice('')
    setError('')
    requestAnimationFrame(() => formRef.current?.scrollIntoView({ behavior: 'smooth', block: 'start' }))
  }
  function resetForm() { setEditingId(0); setForm(emptyForm); setShowPass(false) }

  async function submit(e) {
    e.preventDefault()
    setBusy(true); setError(''); setNotice('')
    try {
      if (editingId) {
        await api.updateUser(editingId, { displayName: form.displayName, designation: form.designation, permissions: form.permissions, active: form.active, password: form.password })
        setNotice(t('admin.usersSaved'))
      } else {
        await api.createUser({ username: form.username, displayName: form.displayName, designation: form.designation, password: form.password, permissions: form.permissions, active: form.active })
        setNotice(t('admin.usersCreated'))
      }
      resetForm()
      await load()
    } catch (err) {
      setError(err.message || t('admin.usersSaveError'))
    } finally { setBusy(false) }
  }

  async function toggleActive(user) {
    setError(''); setNotice('')
    try {
      await api.updateUser(user.id, { displayName: user.displayName, designation: user.designation || '', permissions: user.permissions || [], active: user.active === false, password: '' })
      setNotice(user.active === false ? L('ইউজার সক্রিয় করা হয়েছে', 'User enabled') : L('ইউজার বন্ধ করা হয়েছে', 'User disabled'))
      await load()
    } catch (err) { setError(err.message || t('admin.usersSaveError')) }
  }

  async function remove(user) {
    if (!window.confirm(t('admin.usersDeleteConfirm', { name: user.username }))) return
    try {
      await api.deleteUser(user.id)
      if (editingId === user.id) resetForm()
      await load()
    } catch (err) { setError(err.message || t('admin.usersSaveError')) }
  }

  const allOn = ALL_IDS.every((id) => form.permissions.includes(id))

  return (
    <div className="container admin-users au">
      <p className="lead">{t('admin.usersLead')}</p>
      {error ? <p className="form-error" role="alert">{error}</p> : null}
      {notice ? <p className="admission-ok" role="status">{notice}</p> : null}

      <div className="au-grid">
        <form ref={formRef} className="au-card au-form" onSubmit={submit} autoComplete="off">
          <div className="au-card-head">
            <h3>{editingId ? t('admin.usersEdit') : t('admin.usersAdd')}</h3>
            {editingId ? <span className="au-badge au-badge-edit">{form.username}</span> : null}
          </div>

          <div className="au-fields">
            <label className="au-field">
              <span>{t('admin.usersUsername')}{!editingId ? <em>*</em> : null}</span>
              <input required={!editingId} disabled={Boolean(editingId)} value={form.username} onChange={(e) => setForm({ ...form, username: e.target.value })} autoComplete="off" placeholder={L('যেমন: office', 'e.g. office')} />
            </label>
            <label className="au-field">
              <span>{t('admin.usersName')}</span>
              <input value={form.displayName} onChange={(e) => setForm({ ...form, displayName: e.target.value })} />
            </label>
            <label className="au-field">
              <span>{t('admin.designation')}</span>
              <input value={form.designation} onChange={(e) => setForm({ ...form, designation: e.target.value })} />
            </label>
            <label className="au-field">
              <span>{editingId ? t('admin.usersNewPassword') : t('login.pass')}{!editingId ? <em>*</em> : null}</span>
              <span className="au-pass">
                <input type={showPass ? 'text' : 'password'} required={!editingId} value={form.password} onChange={(e) => setForm({ ...form, password: e.target.value })} autoComplete="new-password" />
                <button type="button" className="au-pass-toggle" onClick={() => setShowPass((v) => !v)} aria-pressed={showPass}>
                  {showPass ? L('লুকান', 'Hide') : L('দেখুন', 'Show')}
                </button>
              </span>
            </label>
          </div>

          <label className="au-switch">
            <input type="checkbox" role="switch" checked={form.active} onChange={(e) => setForm({ ...form, active: e.target.checked })} />
            <span className="au-switch-track" aria-hidden="true"><span /></span>
            <span className="au-switch-text">
              <strong>{t('admin.usersActive')}</strong>
              <small>{form.active ? L('এই ইউজার লগইন করতে পারবেন', 'This user can log in') : L('লগইন বন্ধ থাকবে', 'Login is blocked')}</small>
            </span>
          </label>

          <fieldset className="au-perms">
            <legend>{t('admin.usersAccess')} <span className="au-count">{form.permissions.filter((p) => ALL_IDS.includes(p)).length}/{ALL_IDS.length}</span></legend>
            <div className="au-perm-tools">
              <button type="button" className="au-chip-btn" onClick={() => setGroup(ALL_IDS, true)} disabled={allOn}>✓ {L('সব নির্বাচন', 'Select all')}</button>
              <button type="button" className="au-chip-btn" onClick={() => setGroup(ALL_IDS, false)} disabled={!form.permissions.length}>✕ {L('সব বাদ', 'Clear all')}</button>
            </div>
            {GROUPS.map((g) => {
              const ids = g.pages.filter((id) => ALL_IDS.includes(id))
              const groupOn = ids.every((id) => form.permissions.includes(id))
              return (
                <div className="au-group" key={g.id}>
                  <div className="au-group-head">
                    <strong>{L(g.bn, g.en)}</strong>
                    {ids.length > 1 ? (
                      <button type="button" className="au-link" onClick={() => setGroup(ids, !groupOn)}>{groupOn ? L('এই গ্রুপ বাদ', 'Clear group') : L('এই গ্রুপ সব', 'Select group')}</button>
                    ) : null}
                  </div>
                  <div className="au-perm-grid">
                    {ids.map((id) => (
                      <label key={id} className={`au-perm${form.permissions.includes(id) ? ' is-on' : ''}`}>
                        <input type="checkbox" checked={form.permissions.includes(id)} onChange={() => togglePerm(id)} />
                        <span>{pageLabel(id)}</span>
                      </label>
                    ))}
                  </div>
                </div>
              )
            })}
            <small className="au-hint">{L('"অ্যাবাউট" দিলে "ক্যাম্পাস জীবন" এডিটও খুলবে। প্রোফাইল সবার জন্য খোলা।', '"About" also opens the "Campus life" editor. Profile is always available.')}</small>
          </fieldset>

          <div className="au-actions">
            <button className="btn-orange" type="submit" disabled={busy}>
              {busy ? t('admin.profileSaving') : editingId ? t('admin.usersSave') : t('admin.usersCreate')}
            </button>
            {editingId ? <button type="button" className="btn-outline" onClick={resetForm}>{t('admin.usersCancel')}</button> : null}
          </div>
        </form>

        <section className="au-card au-list" aria-label={t('admin.users')}>
          <div className="au-card-head">
            <h3>{L('ইউজার তালিকা', 'Users')}</h3>
            <span className="au-count">{users.length}</span>
          </div>
          {!users.length ? <p className="au-empty">{L('এখনো কোনো ইউজার নেই', 'No users yet')}</p> : null}
          <ul className="au-users">
            {users.map((user) => {
              const isAdmin = user.role === 'admin'
              const off = user.active === false
              return (
                <li key={user.id} className={`au-user${off ? ' is-off' : ''}${editingId === user.id ? ' is-editing' : ''}`}>
                  <div className="au-user-main">
                    <span className="au-avatar" aria-hidden="true">{(user.displayName || user.username || '?').trim().charAt(0).toUpperCase()}</span>
                    <div className="au-user-id">
                      <strong>{user.displayName || user.username}</strong>
                      <small>@{user.username}{user.designation ? ` · ${user.designation}` : ''}</small>
                    </div>
                    <div className="au-user-badges">
                      <span className={`au-badge ${isAdmin ? 'au-badge-admin' : 'au-badge-sub'}`}>{isAdmin ? t('admin.administrator') : t('admin.subAdmin')}</span>
                      <span className={`au-badge ${off ? 'au-badge-off' : 'au-badge-on'}`}>{off ? t('admin.usersDisabled') : t('admin.usersActive')}</span>
                    </div>
                  </div>
                  <div className="au-user-perms">
                    {isAdmin ? <span className="au-perm-badge is-all">{t('admin.usersAllAccess')}</span> : (user.permissions || []).length ? (user.permissions || []).map((id) => <span key={id} className="au-perm-badge">{pageLabel(id)}</span>) : <span className="au-perm-badge is-none">{L('কোনো পেজ নেই', 'No pages')}</span>}
                  </div>
                  {!isAdmin ? (
                    <div className="au-user-actions">
                      <button type="button" className="au-act au-act-edit" onClick={() => startEdit(user)}>✎ {L('সম্পাদনা', 'Edit')}</button>
                      <button type="button" className="au-act" onClick={() => toggleActive(user)}>{off ? L('▶ চালু করুন', '▶ Enable') : L('⏸ বন্ধ করুন', '⏸ Disable')}</button>
                      <button type="button" className="au-act au-act-del" onClick={() => remove(user)}>🗑 {t('admin.deleteMenu')}</button>
                    </div>
                  ) : <div className="au-user-actions"><small className="au-muted">{L('মূল অ্যাডমিন — এখানে বদলানো যায় না', 'Main admin — managed from Profile')}</small></div>}
                </li>
              )
            })}
          </ul>
        </section>
      </div>
    </div>
  )
}
