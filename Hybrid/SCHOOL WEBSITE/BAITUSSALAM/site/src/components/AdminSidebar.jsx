import { useEffect, useState } from 'react'
import { api } from '../lib/api.js'
import { useApp } from '../context/AppContext.jsx'
import { useLang } from '../context/LanguageContext.jsx'
import AdminThemePanel from './AdminThemePanel.jsx'
import {
  IconClose,
  IconDoc,
  IconGear,
  IconImage,
  IconImages,
  IconInfo,
  IconMail,
  IconNewsletter,
  IconPhone,
  IconQuestion,
  IconShare,
  IconUser,
} from './Icons.jsx'

const ITEMS = [
  { id: 'profile', icon: IconUser, labelKey: 'admin.profile' },
  { id: 'menus', icon: IconDoc, labelKey: 'admin.menus' },
  { id: 'slider', icon: IconImage, labelKey: 'admin.homeSlider' },
  { id: 'admissions', icon: IconUser, labelKey: 'admin.admissions' },
  { id: 'career', icon: IconDoc, labelKey: 'admin.career' },
  { id: 'careerApps', icon: IconUser, labelKey: 'admin.careerApps' },
  { id: 'footer', icon: IconImages, labelKey: 'admin.gallery' },
  { id: 'blog', icon: IconDoc, labelKey: 'admin.blog' },
  { id: 'about', icon: IconInfo, labelKey: 'admin.about' },
  { id: 'campus', icon: IconImages, labelKey: 'admin.campus' },
  { id: 'messages', icon: IconMail, labelKey: 'admin.messages' },
  { id: 'qa', icon: IconQuestion, labelKey: 'admin.qa' },
  { id: 'subscribers', icon: IconNewsletter, labelKey: 'admin.subscribers' },
  { id: 'socials', icon: IconShare, labelKey: 'admin.socials' },
  { id: 'contact', icon: IconPhone, labelKey: 'admin.contact' },
  { id: 'donations', icon: IconNewsletter, labelKey: 'admin.donations' },
  { id: 'users', icon: IconUser, labelKey: 'admin.users' },
]

export default function AdminSidebar({ tab, onTab, open, onClose, qaPending = 0, onQaPending }) {
  const { adminProfile, canAccess, isSuperAdmin } = useApp()
  const { t } = useLang()
  const [themeOpen, setThemeOpen] = useState(false)

  useEffect(() => {
    if (!canAccess?.('qa')) return undefined
    let cancelled = false
    api.qaAdmin({ status: 'pending' })
      .then((data) => {
        if (!cancelled) onQaPending?.(Number(data.pendingCount || 0))
      })
      .catch(() => {})
    return () => {
      cancelled = true
    }
  }, [canAccess, onQaPending])


  return (
    <aside className={`admin-sidebar ${open ? 'is-open' : ''}`}>
      <div className="admin-sidebar-top">
        <button type="button" className="admin-sidebar-close" onClick={onClose} aria-label={t('nav.menu')}>
          <IconClose />
        </button>
      </div>

      <div className="admin-profile">
        <button
          type="button"
          className="admin-avatar"
          onClick={() => {
            onTab('profile')
            onClose()
          }}
        >
          <span className="admin-avatar-orb is-left" aria-hidden="true" />
          <span className="admin-avatar-orb is-right" aria-hidden="true" />
          <span className="admin-avatar-ring" aria-hidden="true" />
          <img
            src={adminProfile?.photo || '/admin-avatar.png'}
            alt={adminProfile?.name || t('admin.administrator')}
          />
        </button>
        <strong>{adminProfile?.name || t('admin.administrator')}</strong>
        <small className="admin-designation">
          {adminProfile?.designation || (isSuperAdmin ? t('admin.administrator') : t('admin.subAdmin'))}
        </small>
      </div>

      <nav className="admin-side-nav">
        {ITEMS.filter((item) => canAccess?.(item.id)).map((item) => {
          const Icon = item.icon
          return (
            <button
              key={item.id}
              type="button"
              className={tab === item.id ? 'is-active' : ''}
              onClick={() => {
                onTab(item.id)
                onClose()
              }}
            >
              <span className="admin-nav-ico">
                <Icon />
              </span>
              <span>{t(item.labelKey)}</span>
              {item.id === 'qa' && qaPending > 0 ? <em className="admin-nav-badge">{qaPending}</em> : null}
            </button>
          )
        })}
      </nav>

      <div className="admin-sidebar-foot">
        {themeOpen ? <AdminThemePanel onClose={() => setThemeOpen(false)} /> : null}
        <button
          type="button"
          className={`admin-theme-btn ${themeOpen ? 'is-open' : ''}`}
          onClick={(e) => {
            e.preventDefault()
            setThemeOpen((open) => !open)
          }}
          aria-label={t('admin.theme')}
        >
          <IconGear />
          <span>{t('admin.theme')}</span>
        </button>
      </div>
    </aside>
  )
}
