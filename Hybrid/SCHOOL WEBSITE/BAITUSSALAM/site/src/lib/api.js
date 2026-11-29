const TOKEN_KEY = 'baitussalam-site-token'

const APP_ROUTES = ['/apply-online', '/admin', '/login', '/gallery', '/videos', '/blog', '/notices', '/notice', '/events', '/teachers', '/about', '/contact', '/donate', '/career', '/project', '/qa', '/p']

export function appBase() {
  if (typeof window === 'undefined') return ''
  const injected = window.SITE_BASE || window.SAFA_BASE
  if (typeof injected === 'string' && injected.trim()) {
    return injected.replace(/\/$/, '')
  }
  const script = document.querySelector('script[src*="/assets/"], script[src*="assets/"]')
  if (script) {
    try {
      const pathname = new URL(script.getAttribute('src'), window.location.href).pathname
      const cut = pathname.replace(/\/assets\/[^/]+$/, '').replace(/\/$/, '')
      if (cut) return cut
    } catch {
      /* ignore */
    }
  }
  let path = (window.location.pathname || '/').replace(/\/index\.php$/i, '').replace(/\/+$/, '') || '/'
  // CMS pages /p/:slug must be stripped before leaf routes like /donate
  // (otherwise /p/donate falsely yields base "/p" and breaks /brand logos).
  const cms = path.match(/^(.*)\/p\/[^/]+$/)
  if (cms) return (cms[1] || '').replace(/\/$/, '')

  const routes = APP_ROUTES.filter((r) => r !== '/p').slice().sort((a, b) => b.length - a.length)
  for (const route of routes) {
    if (path === route) return ''
    if (path.endsWith(route)) {
      const prefix = path.slice(0, -route.length)
      if (prefix === '' || prefix.endsWith('/')) return prefix.replace(/\/$/, '')
    }
  }
  return path === '/' ? '' : path
}

export function mediaUrl(src) {
  if (!src || /^https?:\/\//i.test(src) || src.startsWith('data:')) return src
  const path = src.startsWith('/') ? src : `/${src}`
  const base = appBase()
  if (!base) return path
  if (path === base || path.startsWith(`${base}/`)) return path
  return `${base}${path}`
}

function apiUrl(path) {
  const normalized = path.startsWith('/') ? path : `/${path}`
  if (import.meta.env.DEV) {
    return normalized
  }
  const [routePath, query = ''] = normalized.replace(/^\/api\/?/, '').split('?')
  // Keep query parameters as real GET parameters; encoding them into "route" made PHP ignore them.
  return `${appBase()}/api/index.php?route=${encodeURIComponent(routePath)}${query ? `&${query}` : ''}`
}

export function getToken() {
  return localStorage.getItem(TOKEN_KEY) || ''
}

export function setToken(token) {
  if (token) localStorage.setItem(TOKEN_KEY, token)
  else localStorage.removeItem(TOKEN_KEY)
}

async function request(path, options = {}) {
  const headers = { ...(options.headers || {}) }
  const token = getToken()
  if (token) {
    headers.Authorization = `Bearer ${token}`
    headers['X-Auth-Token'] = token
  }
  if (options.body && !(options.body instanceof FormData) && !headers['Content-Type']) {
    headers['Content-Type'] = 'application/json'
  }

  const res = await fetch(path, { ...options, headers })
  const data = await res.json().catch(() => ({}))
  if (!res.ok) {
    const err = new Error(data.messageEn || data.error || 'Request failed')
    err.code = data.code || ''
    err.data = data
    err.status = res.status
    throw err
  }
  return data
}

export const api = {
 publicPeople:signal=>request(apiUrl('/api/edu/people'),{signal}),
 siteIdentity:()=>request(apiUrl('/api/site-identity')),
 saveSiteIdentity:body=>request(apiUrl('/api/site-identity'),{method:'POST',body}),
 galleryLimits:()=>request(apiUrl('/api/gallery-limits')),
 uploadGalleryImage:body=>request(apiUrl('/api/gallery-upload'),{method:'POST',body}),
 homeIntro:()=>request(apiUrl('/api/home-intro')),
 campusFeatures:()=>request(apiUrl('/api/campus-features')),
 saveCampusFeatures:body=>request(apiUrl('/api/campus-features'),{method:'POST',body:JSON.stringify(body)}),
 saveHomeIntro:body=>request(apiUrl('/api/home-intro'),{method:'POST',body}),
 institutionConfig: () => request(apiUrl('/api/institution-config')),
 saveInstitutionConfig: body => request(apiUrl('/api/institution-config'),{method:'POST',body:JSON.stringify(body)}),
  projects: () => request(apiUrl('/api/projects')),
  project: (slug) => request(apiUrl(`/api/projects/${slug}`)),
  createProject: (body) => request(apiUrl('/api/projects'), { method: 'POST', body }),
  deleteProject: (id) => request(apiUrl(`/api/projects/${id}`), { method: 'DELETE' }),
  login: (username, password) =>
    request(apiUrl('/api/auth/login'), {
      method: 'POST',
      body: JSON.stringify({ username, password }),
    }),
  me: () => request(apiUrl('/api/auth/me')),
  logout: () => request(apiUrl('/api/auth/logout'), { method: 'POST' }),
  users: () => request(apiUrl('/api/users')),
  createUser: (body) =>
    request(apiUrl('/api/users'), { method: 'POST', body: JSON.stringify(body) }),
  updateUser: (id, body) =>
    request(apiUrl(`/api/users/${id}`), { method: 'POST', body: JSON.stringify(body) }),
  deleteUser: (id) => request(apiUrl(`/api/users/${id}`), { method: 'DELETE' }),
  qaPublic: (params = {}, signal) => {
    const qs = new URLSearchParams()
    Object.entries(params).forEach(([key, value]) => {
      if (value != null && String(value) !== '') qs.set(key, String(value))
    })
    const suffix = qs.toString() ? `?${qs}` : ''
    return request(apiUrl(`/api/qa${suffix}`), signal ? { signal } : {})
  },
  qaSubmit: (payload) =>
    request(apiUrl('/api/qa'), {
      method: 'POST',
      body: JSON.stringify(payload),
    }),
  qaAdmin: (params = {}) => {
    const qs = new URLSearchParams()
    Object.entries(params).forEach(([key, value]) => {
      if (value != null && String(value) !== '') qs.set(key, String(value))
    })
    const suffix = qs.toString() ? `?${qs}` : ''
    return request(apiUrl(`/api/qa/manage${suffix}`))
  },
  qaSave: (id, body) =>
    request(apiUrl(`/api/qa/manage/${id}`), { method: 'POST', body: JSON.stringify(body) }),
  qaDelete: (id) => request(apiUrl(`/api/qa/manage/${id}`), { method: 'DELETE' }),
    sendMessage: (payload) =>
    request(apiUrl('/api/messages'), {
      method: 'POST',
      body: JSON.stringify(payload),
    }),
  messages: () => request(apiUrl('/api/messages')),
  deleteMessage: (id) => request(apiUrl(`/api/messages/${id}`), { method: 'DELETE' }),
  subscribe: (email) =>
    request(apiUrl('/api/subscribers'), {
      method: 'POST',
      body: JSON.stringify({ email }),
    }),
  subscribers: () => request(apiUrl('/api/subscribers')),
  deleteSubscriber: (id) => request(apiUrl(`/api/subscribers/${id}`), { method: 'DELETE' }),
  settings: () => request(apiUrl('/api/settings')),
  saveTheme: (theme) =>
    request(apiUrl('/api/theme'), {
      method: 'POST',
      body: JSON.stringify(theme),
    }),
  saveProfile: (body) => request(apiUrl('/api/profile'), { method: 'POST', body }),
  saveSocials: (links) =>
    request(apiUrl('/api/socials'), {
      method: 'POST',
      body: JSON.stringify(links),
    }),
  hero: () => request(apiUrl('/api/hero')),
  saveHero: (body) => request(apiUrl('/api/hero'), { method: 'POST', body }),
  footerGallery: () => request(apiUrl('/api/footer-gallery')),
  saveFooterGallery: (body) => request(apiUrl('/api/footer-gallery'), { method: 'POST', body }),
  videos: () => request(apiUrl('/api/videos')),
  saveVideos: (videos) => request(apiUrl('/api/videos'), { method: 'POST', body: JSON.stringify({ videos }) }),
  posts: () => request(apiUrl('/api/posts')),
  savePost: (body) => request(apiUrl('/api/posts'), { method: 'POST', body }),
  deletePost: (id) => request(apiUrl(`/api/posts/${id}`), { method: 'DELETE' }),
  pages: () => request(apiUrl('/api/pages')),
  savePages: (body) => request(apiUrl('/api/pages'), { method: 'POST', body }),
  menus: () => request(apiUrl('/api/menus')),
  saveMenus: (body) => request(apiUrl('/api/menus'), { method: 'POST', body }),
  eduHome: () => request(apiUrl('/api/edu/home')),
  admissionForm: (schoolId) => request(apiUrl(`/api/admissions/form${Number(schoolId) > 0 ? `?schoolId=${Number(schoolId)}` : ''}`)),
  admissionOptions: (params = {}) => {
    const qs = new URLSearchParams()
    Object.entries(params).forEach(([key, value]) => {
      if (value != null && String(value) !== '') qs.set(key, String(value))
    })
    const suffix = qs.toString() ? `?${qs}` : ''
    return request(apiUrl(`/api/admissions/options${suffix}`))
  },
  submitAdmission: (body) => request(apiUrl('/api/admissions'), { method: 'POST', body }),
  admissions: () => request(apiUrl('/api/admissions')),
  confirmAdmission: (id, body = {}) =>
    request(apiUrl(`/api/admissions/${id}/confirm`), { method: 'POST', body: JSON.stringify(body) }),
  deleteAdmission: (id) => request(apiUrl(`/api/admissions/${id}`), { method: 'DELETE' }),
  jobs: () => request(apiUrl('/api/jobs')),
  job: (id) => request(apiUrl(`/api/jobs/${id}`)),
  applyJob: (id, body) => request(apiUrl(`/api/jobs/${id}/apply`), { method: 'POST', body }),
  manageJobs: () => request(apiUrl('/api/jobs/manage')),
  saveJob: (body) => request(apiUrl('/api/jobs'), { method: 'POST', body }),
  deleteJob: (id) => request(apiUrl(`/api/jobs/${id}`), { method: 'DELETE' }),
  jobApplications: (params = {}) => {
    const qs = new URLSearchParams()
    Object.entries(params).forEach(([key, value]) => {
      if (value != null && String(value) !== '') qs.set(key, String(value))
    })
    const suffix = qs.toString() ? `?${qs}` : ''
    return request(apiUrl(`/api/job-applications${suffix}`))
  },
  setJobApplicationStatus: (id, status) =>
    request(apiUrl(`/api/job-applications/${id}/status`), {
      method: 'POST',
      body: JSON.stringify({ status }),
    }),
  donationsPublic: () => request(apiUrl('/api/donations')),
  submitDonation: (body) => request(apiUrl('/api/donations/submit'), { method: 'POST', body: JSON.stringify(body) }),
  donationCategories: () => request(apiUrl('/api/donations/categories')),
  saveDonationCategory: (body) => request(apiUrl('/api/donations/categories'), { method: 'POST', body: JSON.stringify(body) }),
  deleteDonationCategory: (id) => request(apiUrl(`/api/donations/categories/${id}`), { method: 'DELETE' }),
  donationAccounts: () => request(apiUrl('/api/donations/accounts')),
  saveDonationAccount: (body) => request(apiUrl('/api/donations/accounts'), { method: 'POST', body: JSON.stringify(body) }),
  deleteDonationAccount: (id) => request(apiUrl(`/api/donations/accounts/${id}`), { method: 'DELETE' }),
  donationSubmissions: () => request(apiUrl('/api/donations/submissions')),
  setDonationSubmissionStatus: (id, status) =>
    request(apiUrl(`/api/donations/submissions/${id}/status`), { method: 'POST', body: JSON.stringify({ status }) }),
  async downloadJobCv(id) {
    const headers = {}
    const token = getToken()
    if (token) {
      headers.Authorization = `Bearer ${token}`
      headers['X-Auth-Token'] = token
    }
    const res = await fetch(apiUrl(`/api/job-applications/${id}/cv`), { headers })
    if (!res.ok) {
      const data = await res.json().catch(() => ({}))
      throw new Error(data.error || 'Could not download CV.')
    }
    const blob = await res.blob()
    const name = (res.headers.get('content-disposition') || '').match(/filename="?([^"]+)"?/i)?.[1] || `cv-${id}`
    const url = URL.createObjectURL(blob)
    const link = document.createElement('a')
    link.href = url
    link.download = decodeURIComponent(name)
    link.click()
    URL.revokeObjectURL(url)
  },
}
