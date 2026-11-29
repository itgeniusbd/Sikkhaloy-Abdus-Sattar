import { useEffect, useState } from 'react'
import { api } from '../lib/api.js'
import { useLang } from '../context/LanguageContext.jsx'
import DonationBand from '../components/DonationBand.jsx'

export default function Donate() {
  const { t, lang } = useLang()
  const [accounts, setAccounts] = useState([])
  const [categories, setCategories] = useState([])
  const [error, setError] = useState('')

  useEffect(() => {
    api
      .donationsPublic()
      .then((data) => {
        setAccounts(data.accounts || [])
        setCategories(data.categories || [])
      })
      .catch((err) => setError(err.message || t('donation.failed')))
  }, [t])

  function text(bn, en) {
    return lang === 'bn' ? bn || en : en || bn
  }

  return (
    <div className="donation-page">
      <section className="section">
        <div className="container">
          <p className="eyebrow">{t('donation.eyebrow')}</p>
          <h1 className="section-title">{t('donation.title')}</h1>
          <p className="lead">{t('donation.pageLead')}</p>
          {error ? <p className="form-error">{error}</p> : null}

          <h2 className="section-title" style={{ fontSize: 24 }}>
            {t('donation.accountsTitle')}
          </h2>
          {accounts.length === 0 ? (
            <div className="donation-empty">{t('donation.noAccounts')}</div>
          ) : (
            <div className="donation-accounts">
              {accounts.map((a) => (
                <article key={a.id} className="donation-account-card">
                  <h3>
                    {text(a.labelBn, a.labelEn) ||
                      (a.accountType === 'bank' ? t('donation.bankAccount') : t('donation.mobileAccount'))}
                  </h3>
                  <div className="meta">
                    {a.provider ? <div>{a.provider}</div> : null}
                    {a.accountName ? <div>{a.accountName}</div> : null}
                    {a.accountNumber ? <div className="num">{a.accountNumber}</div> : <div className="donation-empty">{t('donation.numberUnset')}</div>}
                    {a.bankName ? (
                      <div>
                        {a.bankName}
                        {a.branchName ? ` · ${a.branchName}` : ''}
                      </div>
                    ) : null}
                    {a.routingNumber ? (
                      <div>
                        {t('donation.routing')}: {a.routingNumber}
                      </div>
                    ) : null}
                    {text(a.instructionsBn, a.instructionsEn) ? <p>{text(a.instructionsBn, a.instructionsEn)}</p> : null}
                  </div>
                </article>
              ))}
            </div>
          )}

          <h2 className="section-title" style={{ fontSize: 24, marginTop: 36 }}>
            {t('donation.fundsTitle')}
          </h2>
          {categories.length === 0 ? (
            <div className="donation-empty">{t('donation.noFundsYet')}</div>
          ) : (
            <div className="donation-accounts">
              {categories.map((c) => (
                <article key={c.id} className="donation-account-card">
                  <h3>{text(c.nameBn, c.nameEn)}</h3>
                  <p className="meta">{text(c.descriptionBn, c.descriptionEn)}</p>
                </article>
              ))}
            </div>
          )}

          <div style={{ marginTop: 36 }}>
            <DonationBand mode="form" />
          </div>
        </div>
      </section>
    </div>
  )
}
