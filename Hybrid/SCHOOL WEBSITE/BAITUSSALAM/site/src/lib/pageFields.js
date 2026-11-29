/** Bilingual CMS page fields with legacy single-value = BN (and EN fallback). */

const TEXT_KEYS = ['eyebrow', 'title', 'lead', 'body', 'address']

export function migratePageFields(page) {
  if (!page || typeof page !== 'object') return page || {}
  const next = { ...page }
  for (const key of TEXT_KEYS) {
    const bnKey = `${key}Bn`
    const enKey = `${key}En`
    const legacy = next[key]
    if ((next[bnKey] == null || String(next[bnKey]).trim() === '') && legacy != null && String(legacy).trim() !== '') {
      next[bnKey] = legacy
    }
    if ((next[key] == null || String(next[key]).trim() === '') && next[bnKey]) {
      next[key] = next[bnKey]
    }
    if (next[enKey] == null) next[enKey] = next[enKey] || ''
  }
  if (Array.isArray(next.features)) {
    /* keep */
  } else if (typeof next.featuresText === 'string') {
    /* admin draft */
  }
  return next
}

export function localizePageFields(page, lang = 'bn') {
  const src = migratePageFields(page)
  const pick = (key) => {
    const bn = String(src[`${key}Bn`] ?? '').trim()
    const en = String(src[`${key}En`] ?? '').trim()
    const legacy = String(src[key] ?? '').trim()
    if (lang === 'bn') return bn || legacy || en
    return en || legacy || bn
  }
  return {
    ...src,
    eyebrow: pick('eyebrow'),
    title: pick('title'),
    lead: pick('lead'),
    body: pick('body'),
    address: pick('address'),
  }
}
