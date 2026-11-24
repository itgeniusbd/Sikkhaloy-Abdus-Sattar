import { useEffect, useState } from 'react'
import defaults from '../../api/campus_features_defaults.json'
import { api } from './api.js'
export { defaults as DEFAULT_CAMPUS_FEATURES }

/** Loads admin-managed campus cards. Defaults render until the API answers; an admin-emptied list hides the section. */
export function useCampusFeatures() {
  const [value, setValue] = useState(defaults)
  const [error, setError] = useState('')
  const [loaded, setLoaded] = useState(false)
  useEffect(() => {
    let active = true
    api
      .campusFeatures()
      .then((v) => { if (active && Array.isArray(v?.items)) setValue({ ...defaults, ...v }) })
      .catch((e) => { if (active) setError(e.message) })
      .finally(() => { if (active) setLoaded(true) })
    return () => { active = false }
  }, [])
  const setItems = (items) => setValue((prev) => ({ ...prev, items }))
  return { value, setValue, items: value.items, setItems, error, loaded }
}

export function campusLocale(item, lang) {
  const pick = (k) => (lang === 'bn' ? item[k + 'Bn'] || item[k + 'En'] : item[k + 'En'] || item[k + 'Bn']) || ''
  return { title: pick('title'), desc: pick('desc') }
}

/** Section eyebrow/heading: chosen language, falling back to the other (EN blank → BN). */
export function campusHeader(v, lang) {
  const pick = (k) => (lang === 'bn' ? v[k + 'Bn'] || v[k + 'En'] : v[k + 'En'] || v[k + 'Bn']) || defaults[k + (lang === 'bn' ? 'Bn' : 'En')]
  return { eyebrow: pick('eyebrow'), title: pick('title') }
}
