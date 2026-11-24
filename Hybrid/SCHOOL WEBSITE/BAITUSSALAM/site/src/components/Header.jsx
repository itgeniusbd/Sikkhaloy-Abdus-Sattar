import NavIcon from './NavIcon.jsx'
import { mediaUrl } from '../lib/api.js'
import { useEffect, useLayoutEffect, useRef, useState } from 'react'
import { NavLink, Link, useLocation } from 'react-router-dom'
import { useApp } from '../context/AppContext.jsx'
import { useLang } from '../context/LanguageContext.jsx'
import { menuLabel, menuPath, visibleMenu } from '../data/menu.js'
import { payOnlineHref } from '../lib/socials.js'

const DESKTOP_MIN = 1100
const PINNED_NAV = new Set(['home', 'about', 'admission', 'gallery', 'notice', 'notices', 'contact', 'donate'])

function isPinnedNav(item) {
  const keys = [item?.type, item?.id, item?.slug].map((value) => String(value || '').toLowerCase())
  return keys.some((key) => PINNED_NAV.has(key))
}


function sameIds(a, b) {
  return Array.isArray(a) && Array.isArray(b) && a.length === b.length && a.every((id, index) => id === b[index])
}

function isAuthMenu(item) {
  const id = String(item?.id || item?.slug || item?.type || '').toLowerCase()
  return id === 'login' || id === 'admin'
}

function ItemInner({ item, lang, name }) {
  return (
    <>
      <NavIcon item={item} />
      <span>{menuLabel(item, lang, name)}</span>
    </>
  )
}

function NavEntry({
  item, lang, name, itemActive, closeAll, openId, openMenu, scheduleClose, compact, setOpenId,
}) {
  const children = item.children || []
  const hasKids = children.length > 0
  const path = menuPath(item)
  return (
    <div
      data-menu-id={item.id}
      onFocus={() => window.clearTimeout(scheduleClose.timerRef?.current)}
      onKeyDown={(event) => {
        if (event.key === 'Escape') {
          event.preventDefault()
          event.stopPropagation()
          setOpenId('')
          event.currentTarget.querySelector(':scope > button')?.focus()
        }
      }}
      className={`nav-item ${hasKids ? 'has-kids' : ''} ${openId === item.id ? 'is-open' : ''}`}
      onMouseEnter={() => {
        if (hasKids && !compact) openMenu(item.id)
      }}
      onMouseLeave={() => {
        if (!compact) scheduleClose()
      }}
    >
      {hasKids ? (
        <button
          type="button"
          onKeyDown={(event) => {
            if (event.key === 'ArrowDown') {
              event.preventDefault()
              openMenu(item.id)
              const group = event.currentTarget.parentElement
              window.requestAnimationFrame(() => group.querySelector('.nav-drop a')?.focus())
            }
          }}
          aria-expanded={openId === item.id}
          aria-controls={`nav-panel-${item.id}`}
          className={itemActive(item) ? 'is-current' : ''}
          onClick={() => {
            if (!compact) openMenu(item.id)
            else setOpenId((id) => (id === item.id ? '' : item.id))
          }}
        >
          <ItemInner item={item} lang={lang} name={name} />
          <svg aria-hidden="true" className="nav-caret" viewBox="0 0 16 16" width="12" height="12"><path d="m3 6 5 5 5-5" fill="none" stroke="currentColor" strokeWidth="1.8" /></svg>
        </button>
      ) : (
        <NavLink
          to={path}
          end={item.type === 'home'}
          className={({ isActive }) => (isActive || itemActive(item) ? 'active' : '')}
          onClick={closeAll}
        >
          <ItemInner item={item} lang={lang} name={name} />
        </NavLink>
      )}
      {hasKids ? (
        <div className="nav-drop" id={`nav-panel-${item.id}`}>
          {children.map((child) => (
            <Link
              key={child.id}
              to={menuPath(child)}
              className={itemActive(child) ? 'active' : ''}
              onClick={closeAll}
            >
              {menuLabel(child, lang, name)}
            </Link>
          ))}
        </div>
      ) : null}
    </div>
  )
}

export default function Header({ dark }) {
  const [open, setOpen] = useState(false)
  const [openId, setOpenId] = useState('')
  const [compact, setCompact] = useState(false)
  const [visibleIds, setVisibleIds] = useState(null)
  const leaveTimer = useRef(0)
  const navRef = useRef(null)
  const sizerRef = useRef(null)
  const moreSizerRef = useRef(null)
  const { authed, institute, menus, settings } = useApp()
  const { t, lang, setLang } = useLang()
  const { pathname } = useLocation()
  const name = (lang === 'bn' ? settings.site_name_bn : settings.site_name_en) || settings.site_name || institute.schoolName || 'Institution Website'
  const dialog = String(settings.site_dialog || institute.dialog || '').trim()
  const wideLogo = settings.site_logo_wide || '/brand/logo-wide.webp'
  const items = visibleMenu(menus).filter((item) => !isAuthMenu(item))
  const payHref = payOnlineHref(settings)
  const visibleItems = compact || visibleIds == null ? items : items.filter((item) => visibleIds.includes(item.id))
  const overflowItems = compact || visibleIds == null ? [] : items.filter((item) => !visibleIds.includes(item.id))
  const moreId = 'nav-more'
  const moreLabel = t('nav.more')

  useEffect(() => {
    const mq = window.matchMedia(`(max-width: ${DESKTOP_MIN - 1}px)`)
    const apply = () => {
      setCompact(mq.matches)
      if (mq.matches) setOpenId('')
    }
    apply()
    mq.addEventListener('change', apply)
    return () => mq.removeEventListener('change', apply)
  }, [])

  useLayoutEffect(() => {
    if (compact) {
      setVisibleIds((prev) => {
        const next = items.map((item) => item.id)
        return sameIds(prev, next) ? prev : next
      })
      return undefined
    }
    const sizer = sizerRef.current
    const nav = navRef.current
    if (!sizer || !nav) return undefined
    function measure() {
      const probes = Array.from(sizer.querySelectorAll(':scope > .nav-item:not(.nav-more-probe)'))
      const moreProbe = moreSizerRef.current
      if (!probes.length) return
      const styles = window.getComputedStyle(sizer)
      const gap = Number.parseFloat(styles.columnGap || styles.gap || '0') || 0
      const budget = nav.clientWidth
      const widths = probes.map((el) => el.getBoundingClientRect().width)
      const ids = items.map((item) => item.id)
      const total = widths.reduce((sum, width) => sum + width, 0) + gap * Math.max(0, widths.length - 1)
      if (total <= budget + 0.5) {
        setVisibleIds((prev) => {
        const next = ids
        return sameIds(prev, next) ? prev : next
      })
        return
      }
      const moreW = moreProbe ? moreProbe.getBoundingClientRect().width : 88
      const pinned = items.map((item) => isPinnedNav(item))
      const chosen = Array(widths.length).fill(false)
      let used = moreW
      const add = (index) => {
        const next = used + (used > moreW ? gap : 0) + widths[index]
        if (used > moreW && next > budget) return false
        used = next
        chosen[index] = true
        return true
      }
      let pinnedFit = true
      for (let i = 0; i < widths.length; i += 1) {
        if (!pinned[i]) continue
        if (!add(i)) { pinnedFit = false; break }
      }
      if (!pinnedFit) {
        used = moreW
        chosen.fill(false)
        for (let i = 0; i < widths.length; i += 1) {
          if (!add(i) && chosen.some(Boolean)) break
        }
      } else {
        for (let i = 0; i < widths.length; i += 1) {
          if (chosen[i]) continue
          add(i)
        }
      }
      if (!chosen.some(Boolean)) chosen[0] = true
      setVisibleIds((prev) => {
        const next = ids.filter((_, index) => chosen[index])
        return sameIds(prev, next) ? prev : next
      })
    }
    measure()
    const observer = new ResizeObserver(measure)
    observer.observe(nav)
    window.addEventListener('resize', measure)
    return () => {
      observer.disconnect()
      window.removeEventListener('resize', measure)
    }
  }, [compact, items, lang, moreLabel])

  useLayoutEffect(() => {
    if (!openId) return undefined
    function fitPopup() {
      const group = Array.from(navRef.current?.querySelectorAll('.nav-item') || []).find((el) => el.dataset.menuId === openId)
      const popup = group?.querySelector('.nav-drop')
      if (!popup) return
      popup.style.left = '0px'
      if (compact) return
      const box = popup.getBoundingClientRect()
      const shift = Math.max(16 - box.left, Math.min(0, window.innerWidth - 16 - box.right))
      popup.style.left = shift + 'px'
    }
    fitPopup()
    window.addEventListener('resize', fitPopup)
    return () => window.removeEventListener('resize', fitPopup)
  }, [openId, open, pathname, lang, menus, compact, visibleIds])

  function closeAll() {
    window.clearTimeout(leaveTimer.current)
    setOpen(false)
    setOpenId('')
  }

  function openMenu(id) {
    window.clearTimeout(leaveTimer.current)
    setOpenId(id)
  }

  function scheduleClose() {
    window.clearTimeout(leaveTimer.current)
    leaveTimer.current = window.setTimeout(() => setOpenId(''), 200)
  }
  scheduleClose.timerRef = leaveTimer

  function itemActive(item) {
    const path = menuPath(item)
    if (item.type === 'home') return pathname === '/'
    if (item.type === 'group' || (item.children || []).length) {
      return (item.children || []).some((child) => itemActive(child))
    }
    return pathname === path || pathname.startsWith(`${path}/`)
  }

  const entryProps = { lang, name, itemActive, closeAll, openId, openMenu, scheduleClose, compact, setOpenId }

  return (
    <header className={`site-header ${dark ? 'is-dark' : ''}`}>
      <div className="container header-inner">
        <Link to="/" className={`brand${wideLogo ? ' has-wide-logo' : ''}`} onClick={closeAll}>
          {wideLogo ? (
            <img
              className="brand-logo-wide"
              src={mediaUrl(wideLogo)}
              alt={name}
            />
          ) : null}
          <img
            className="brand-logo-crest"
            src={mediaUrl(settings.site_logo || institute.logoUrl || '/brand/logo.png')}
            alt={wideLogo ? '' : name}
            width="52"
            height="52"
          />
          <span className="brand-text">
            <strong className="brand-name">{name}</strong>
            {dialog ? <small className="brand-dialog">{dialog}</small> : null}
          </span>
        </Link>

        <div className="header-tools">
          <a className="header-login academy-portal" href="https://hybrid.sikkhaloy.com/login" target="_blank" rel="noreferrer">শিক্ষালয় লগইন</a>
          {payHref ? (
            <a className="header-pay" href={payHref} target="_blank" rel="noreferrer">
              {t('nav.payOnline')}
            </a>
          ) : null}
          <Link className="header-login" to={authed ? '/admin' : '/login'} onClick={closeAll}>
            {authed ? t('nav.admin') : t('nav.login')}
          </Link>
          <div className="lang-switch" role="group" aria-label="Language">
            <button type="button" className={lang === 'bn' ? 'is-active' : ''} onClick={() => setLang('bn')}>
              BN
            </button>
            <button type="button" className={lang === 'en' ? 'is-active' : ''} onClick={() => setLang('en')}>
              EN
            </button>
          </div>
          <button className="nav-toggle" aria-expanded={open} aria-controls="academy-main-nav" aria-label={t('nav.menu')} onClick={() => setOpen((v) => !v)}>
            <span />
            <span />
            <span />
          </button>
        </div>
      </div>

      <div id="academy-main-nav" className={`nav-bar ${open ? 'is-open' : ''}`}>
        <div className="container nav-bar-inner">
          <nav ref={navRef} aria-label="Main navigation">
            {visibleItems.map((item) => (
              <NavEntry key={item.id} item={item} {...entryProps} />
            ))}
            {overflowItems.length ? (
              <div
                data-menu-id={moreId}
                className={`nav-item has-kids nav-more ${openId === moreId ? 'is-open' : ''}`}
                onMouseEnter={() => { if (!compact) openMenu(moreId) }}
                onMouseLeave={() => { if (!compact) scheduleClose() }}
              >
                <button
                  type="button"
                  aria-expanded={openId === moreId}
                  aria-controls={`nav-panel-${moreId}`}
                  className={overflowItems.some(itemActive) ? 'is-current' : ''}
                  onClick={() => setOpenId((id) => (id === moreId ? '' : moreId))}
                >
                  <span className="nav-menu-icon" aria-hidden="true">
                    <svg width="14" height="14" viewBox="0 0 16 16" fill="currentColor"><circle cx="3" cy="8" r="1.5" /><circle cx="8" cy="8" r="1.5" /><circle cx="13" cy="8" r="1.5" /></svg>
                  </span>
                  <span>{moreLabel}</span>
                  <svg aria-hidden="true" className="nav-caret" viewBox="0 0 16 16" width="12" height="12"><path d="m3 6 5 5 5-5" fill="none" stroke="currentColor" strokeWidth="1.8" /></svg>
                </button>
                <div className="nav-drop nav-more-drop" id={`nav-panel-${moreId}`}>
                  {overflowItems.map((item) => {
                    const kids = item.children || []
                    if (kids.length) {
                      return (
                        <div key={item.id} className="nav-more-group">
                          <p className="nav-more-heading">{menuLabel(item, lang, name)}</p>
                          {kids.map((child) => (
                            <Link key={child.id} to={menuPath(child)} className={itemActive(child) ? 'active' : ''} onClick={closeAll}>
                              {menuLabel(child, lang, name)}
                            </Link>
                          ))}
                        </div>
                      )
                    }
                    return (
                      <Link key={item.id} to={menuPath(item)} className={itemActive(item) ? 'active' : ''} onClick={closeAll}>
                        {menuLabel(item, lang, name)}
                      </Link>
                    )
                  })}
                </div>
              </div>
            ) : null}
            <div className="nav-sizer" aria-hidden="true" ref={sizerRef}>
              {items.map((item) => (
                <div key={`sizer-${item.id}`} className="nav-item">
                  <span className={itemActive(item) ? 'is-current' : ''}>
                    <ItemInner item={item} lang={lang} name={name} />
                    {(item.children || []).length ? <svg aria-hidden="true" className="nav-caret" viewBox="0 0 16 16" width="12" height="12"><path d="m3 6 5 5 5-5" fill="none" stroke="currentColor" strokeWidth="1.8" /></svg> : null}
                  </span>
                </div>
              ))}
              <div className="nav-item nav-more-probe" ref={moreSizerRef}>
                <span>
                  <span className="nav-menu-icon" aria-hidden="true">
                    <svg width="14" height="14" viewBox="0 0 16 16" fill="currentColor"><circle cx="3" cy="8" r="1.5" /><circle cx="8" cy="8" r="1.5" /><circle cx="13" cy="8" r="1.5" /></svg>
                  </span>
                  <span>{moreLabel}</span>
                  <svg aria-hidden="true" className="nav-caret" viewBox="0 0 16 16" width="12" height="12"><path d="m3 6 5 5 5-5" fill="none" stroke="currentColor" strokeWidth="1.8" /></svg>
                </span>
              </div>
            </div>
          </nav>
        </div>
      </div>
    </header>
  )
}
