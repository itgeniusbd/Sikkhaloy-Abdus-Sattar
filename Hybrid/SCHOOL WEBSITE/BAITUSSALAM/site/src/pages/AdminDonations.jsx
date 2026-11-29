import { useEffect, useState } from 'react'
import { api } from '../lib/api.js'
import { useLang } from '../context/LanguageContext.jsx'

const emptyCat = { nameBn: '', nameEn: '', descriptionBn: '', descriptionEn: '', sortOrder: 0, active: true }
const emptyAcc = {
  accountType: 'mobile',
  labelBn: '',
  labelEn: '',
  provider: '',
  accountName: '',
  accountNumber: '',
  bankName: '',
  branchName: '',
  routingNumber: '',
  instructionsBn: '',
  instructionsEn: '',
  sortOrder: 0,
  active: true,
}

export default function AdminDonations() {
  const { t } = useLang()
  const [tab, setTab] = useState('accounts')
  const [categories, setCategories] = useState([])
  const [accounts, setAccounts] = useState([])
  const [submissions, setSubmissions] = useState([])
  const [catForm, setCatForm] = useState(emptyCat)
  const [accForm, setAccForm] = useState(emptyAcc)
  const [editCatId, setEditCatId] = useState(0)
  const [editAccId, setEditAccId] = useState(0)
  const [error, setError] = useState('')
  const [notice, setNotice] = useState('')
  const [busy, setBusy] = useState(false)

  async function reload() {
    const [c, a, s] = await Promise.all([
      api.donationCategories(),
      api.donationAccounts(),
      api.donationSubmissions(),
    ])
    setCategories(c.categories || [])
    setAccounts(a.accounts || [])
    setSubmissions(s.submissions || [])
  }

  useEffect(() => {
    reload().catch((err) => setError(err.message || t('donation.failed')))
  }, [t])

  async function saveCategory(e) {
    e.preventDefault()
    setBusy(true)
    setError('')
    setNotice('')
    try {
      await api.saveDonationCategory({ ...catForm, id: editCatId || undefined })
      setCatForm(emptyCat)
      setEditCatId(0)
      setNotice(t('donation.saved'))
      await reload()
    } catch (err) {
      setError(err.message || t('donation.failed'))
    } finally {
      setBusy(false)
    }
  }

  async function saveAccount(e) {
    e.preventDefault()
    setBusy(true)
    setError('')
    setNotice('')
    try {
      await api.saveDonationAccount({ ...accForm, id: editAccId || undefined })
      setAccForm(emptyAcc)
      setEditAccId(0)
      setNotice(t('donation.saved'))
      await reload()
    } catch (err) {
      setError(err.message || t('donation.failed'))
    } finally {
      setBusy(false)
    }
  }

  return (
    <div className="container admin-donation-grid">
      <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap' }}>
        {['accounts', 'categories', 'submissions'].map((id) => (
          <button key={id} type="button" className={tab === id ? 'btn-orange' : 'btn-outline'} onClick={() => setTab(id)}>
            {t(`donation.admin.${id}`)}
          </button>
        ))}
      </div>
      {error ? <p className="form-error">{error}</p> : null}
      {notice ? <p className="lead">{notice}</p> : null}

      {tab === 'categories' ? (
        <div className="admin-donation-card">
          <h2>{editCatId ? t('donation.admin.editCategory') : t('donation.admin.addCategory')}</h2>
          <form onSubmit={saveCategory} className="quote-form">
            <label>{t('donation.nameBn')}<span><input value={catForm.nameBn} onChange={(e) => setCatForm({ ...catForm, nameBn: e.target.value })} /></span></label>
            <label>{t('donation.nameEn')}<span><input value={catForm.nameEn} onChange={(e) => setCatForm({ ...catForm, nameEn: e.target.value })} /></span></label>
            <label className="full">{t('donation.descBn')}<span><textarea rows="2" value={catForm.descriptionBn} onChange={(e) => setCatForm({ ...catForm, descriptionBn: e.target.value })} /></span></label>
            <label className="full">{t('donation.descEn')}<span><textarea rows="2" value={catForm.descriptionEn} onChange={(e) => setCatForm({ ...catForm, descriptionEn: e.target.value })} /></span></label>
            <label><span><input type="checkbox" checked={catForm.active} onChange={(e) => setCatForm({ ...catForm, active: e.target.checked })} /> {t('donation.active')}</span></label>
            <button className="btn-orange" type="submit" disabled={busy}>{busy ? t('donation.sending') : t('donation.save')}</button>
          </form>
          <ul>
            {categories.map((c) => (
              <li key={c.id} style={{ marginBottom: 10 }}>
                <strong>{c.nameBn || c.nameEn}</strong> {c.active ? '' : `(${t('donation.inactive')})`}
                <button type="button" className="btn-outline" style={{ marginLeft: 8 }} onClick={() => { setEditCatId(c.id); setCatForm({ nameBn: c.nameBn, nameEn: c.nameEn, descriptionBn: c.descriptionBn, descriptionEn: c.descriptionEn, sortOrder: c.sortOrder, active: c.active }) }}>{t('donation.edit')}</button>
                <button type="button" className="btn-outline" style={{ marginLeft: 8 }} onClick={() => api.deleteDonationCategory(c.id).then(reload)}>{t('donation.delete')}</button>
              </li>
            ))}
          </ul>
        </div>
      ) : null}

      {tab === 'accounts' ? (
        <div className="admin-donation-card">
          <h2>{editAccId ? t('donation.admin.editAccount') : t('donation.admin.addAccount')}</h2>
          <p className="lead">{t('donation.admin.accountsHint')}</p>
          <form onSubmit={saveAccount} className="quote-form">
            <label>{t('donation.accountType')}
              <span>
                <select value={accForm.accountType} onChange={(e) => setAccForm({ ...accForm, accountType: e.target.value })}>
                  <option value="mobile">{t('donation.mobileAccount')}</option>
                  <option value="bank">{t('donation.bankAccount')}</option>
                </select>
              </span>
            </label>
            <label>{t('donation.provider')}<span><input value={accForm.provider} onChange={(e) => setAccForm({ ...accForm, provider: e.target.value })} placeholder="bKash / Nagad / Rocket" /></span></label>
            <label>{t('donation.labelBn')}<span><input value={accForm.labelBn} onChange={(e) => setAccForm({ ...accForm, labelBn: e.target.value })} /></span></label>
            <label>{t('donation.labelEn')}<span><input value={accForm.labelEn} onChange={(e) => setAccForm({ ...accForm, labelEn: e.target.value })} /></span></label>
            <label>{t('donation.accountName')}<span><input value={accForm.accountName} onChange={(e) => setAccForm({ ...accForm, accountName: e.target.value })} /></span></label>
            <label>{t('donation.accountNumber')}<span><input value={accForm.accountNumber} onChange={(e) => setAccForm({ ...accForm, accountNumber: e.target.value })} placeholder={t('donation.numberOptional')} /></span></label>
            {accForm.accountType === 'bank' ? (
              <>
                <label>{t('donation.bankName')}<span><input value={accForm.bankName} onChange={(e) => setAccForm({ ...accForm, bankName: e.target.value })} /></span></label>
                <label>{t('donation.branchName')}<span><input value={accForm.branchName} onChange={(e) => setAccForm({ ...accForm, branchName: e.target.value })} /></span></label>
                <label>{t('donation.routing')}<span><input value={accForm.routingNumber} onChange={(e) => setAccForm({ ...accForm, routingNumber: e.target.value })} /></span></label>
              </>
            ) : null}
            <label className="full">{t('donation.instructionsBn')}<span><textarea rows="2" value={accForm.instructionsBn} onChange={(e) => setAccForm({ ...accForm, instructionsBn: e.target.value })} /></span></label>
            <label className="full">{t('donation.instructionsEn')}<span><textarea rows="2" value={accForm.instructionsEn} onChange={(e) => setAccForm({ ...accForm, instructionsEn: e.target.value })} /></span></label>
            <label><span><input type="checkbox" checked={accForm.active} onChange={(e) => setAccForm({ ...accForm, active: e.target.checked })} /> {t('donation.active')}</span></label>
            <button className="btn-orange" type="submit" disabled={busy}>{busy ? t('donation.sending') : t('donation.save')}</button>
          </form>
          {accounts.length === 0 ? <div className="donation-empty">{t('donation.noAccounts')}</div> : null}
          <ul>
            {accounts.map((a) => (
              <li key={a.id} style={{ marginBottom: 10 }}>
                <strong>{a.labelBn || a.labelEn || a.provider || a.accountType}</strong> — {a.accountNumber || t('donation.numberUnset')}
                <button type="button" className="btn-outline" style={{ marginLeft: 8 }} onClick={() => { setEditAccId(a.id); setAccForm({ accountType: a.accountType, labelBn: a.labelBn, labelEn: a.labelEn, provider: a.provider, accountName: a.accountName, accountNumber: a.accountNumber, bankName: a.bankName, branchName: a.branchName, routingNumber: a.routingNumber, instructionsBn: a.instructionsBn, instructionsEn: a.instructionsEn, sortOrder: a.sortOrder, active: a.active }) }}>{t('donation.edit')}</button>
                <button type="button" className="btn-outline" style={{ marginLeft: 8 }} onClick={() => api.deleteDonationAccount(a.id).then(reload)}>{t('donation.delete')}</button>
              </li>
            ))}
          </ul>
        </div>
      ) : null}

      {tab === 'submissions' ? (
        <div className="admin-donation-card">
          <h2>{t('donation.admin.submissions')}</h2>
          {submissions.length === 0 ? <div className="donation-empty">{t('donation.noSubmissions')}</div> : (
            <div style={{ overflowX: 'auto' }}>
              <table style={{ width: '100%', borderCollapse: 'collapse' }}>
                <thead>
                  <tr>
                    <th align="left">ID</th>
                    <th align="left">{t('donation.amount')}</th>
                    <th align="left">{t('donation.contact')}</th>
                    <th align="left">{t('donation.transactionId')}</th>
                    <th align="left">{t('donation.fund')}</th>
                    <th align="left">Ref</th>
                    <th align="left">Status</th>
                    <th />
                  </tr>
                </thead>
                <tbody>
                  {submissions.map((s) => (
                    <tr key={s.id}>
                      <td>{s.id}</td>
                      <td>{s.amount}</td>
                      <td>{s.contact}</td>
                      <td>{s.transactionId || s.paymentRef}</td>
                      <td>{s.categoryNameBn || s.categoryNameEn || '—'}</td>
                      <td>{s.paymentRef}</td>
                      <td>{s.status}</td>
                      <td>
                        <button type="button" className="btn-outline" onClick={() => api.setDonationSubmissionStatus(s.id, 'confirmed').then(reload)}>OK</button>
                        <button type="button" className="btn-outline" onClick={() => api.setDonationSubmissionStatus(s.id, 'rejected').then(reload)}>X</button>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </div>
      ) : null}
    </div>
  )
}
