// Campus card icon set. Keys are stored in the campus_features setting; never rename an existing key.
const P = {
  quran: ['M12 6.5C10 5 7 4.6 4 5v13c3-.4 6 0 8 1.5 2-1.5 5-1.9 8-1.5V5c-3-.4-6 0-8 1.5Z', 'M12 6.5v13', 'M7 9.5h2.5M7 12.5h2.5M14.5 9.5H17M14.5 12.5H17'],
  book: ['M5 4.5h10a3 3 0 0 1 3 3V20H8a3 3 0 0 1-3-3V4.5Z', 'M5 17a3 3 0 0 1 3-3h10', 'M9 8h6'],
  star: ['M15.5 4.5a7.5 7.5 0 1 0 4 13.4A6 6 0 0 1 15.5 4.5Z', 'm17.5 7 .7 1.5 1.6.2-1.2 1.1.3 1.6-1.4-.8-1.4.8.3-1.6-1.2-1.1 1.6-.2Z'],
  moon: ['M19 14.5A7.5 7.5 0 1 1 9.5 5a6 6 0 0 0 9.5 9.5Z'],
  mosque: ['M4 20h16', 'M6 20v-7h12v7', 'M7.5 13c0-3 2-4.6 4.5-6 2.5 1.4 4.5 3 4.5 6', 'M12 7V4.5', 'M10.5 20v-3a1.5 1.5 0 0 1 3 0v3', 'M3 20V11M21 20V11'],
  house: ['M4 11.5 12 5l8 6.5', 'M6 10v10h12V10', 'M10 20v-5h4v5'],
  hostel: ['M3 20h18', 'M5 20V8l7-4 7 4v12', 'M9 11h2M13 11h2M9 15h2M13 15h2'],
  users: ['M9 11a3 3 0 1 0 0-6 3 3 0 0 0 0 6Z', 'M3.5 19a5.5 5.5 0 0 1 11 0', 'M17 11.4a2.4 2.4 0 1 0 0-4.8 2.4 2.4 0 0 0 0 4.8Z', 'M15.5 14.2A4.5 4.5 0 0 1 20.5 19'],
  family: ['M7 8a2.5 2.5 0 1 0 0-5 2.5 2.5 0 0 0 0 5ZM17 8a2.5 2.5 0 1 0 0-5 2.5 2.5 0 0 0 0 5Z', 'M3 20v-6a4 4 0 0 1 8 0v6M13 20v-6a4 4 0 0 1 8 0v6', 'M12 15.5a1.8 1.8 0 1 0 0-3.6 1.8 1.8 0 0 0 0 3.6Z'],
  graduation: ['m2.5 9 9.5-4.5L21.5 9 12 13.5Z', 'M6.5 11v4.5c1.5 1.3 3.4 2 5.5 2s4-.7 5.5-2V11', 'M21.5 9v5'],
  computer: ['M4 5h16v10H4Z', 'M9 19h6M12 15v4'],
  globe: ['M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18Z', 'M3 12h18', 'M12 3c2.5 2.6 3.8 5.6 3.8 9s-1.3 6.4-3.8 9c-2.5-2.6-3.8-5.6-3.8-9S9.5 5.6 12 3Z'],
  heart: ['M12 20s-7-4.4-7-10a4 4 0 0 1 7-2.6A4 4 0 0 1 19 10c0 5.6-7 10-7 10Z'],
  shield: ['M12 3 5 6v5.5c0 4.4 3 8 7 9.5 4-1.5 7-5.1 7-9.5V6Z', 'm9 12 2 2 4-4'],
  clock: ['M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18Z', 'M12 7v5l3 2'],
  calendar: ['M4 6h16v14H4Z', 'M4 10h16M8 3v5M16 3v5', 'M8 14h2M14 14h2M8 17h2'],
  award: ['M12 15a6 6 0 1 0 0-12 6 6 0 0 0 0 12Z', 'm8.5 14-1.5 7 5-2.5 5 2.5-1.5-7'],
  certificate: ['M4 4h16v12H4Z', 'M8 8h8M8 11h5', 'M15 14a2 2 0 1 0 0 .1', 'm14 15.5-.5 4.5 1.5-1 1.5 1-.5-4.5'],
  library: ['M4 20h16', 'M6 17V7M10 17V7M14 17V7', 'm17 7.5 2.5 9', 'M5 7h10'],
  pen: ['m15 4 5 5L9 20H4v-5Z', 'm13 6 5 5'],
  bus: ['M5 4h14v12H5Z', 'M5 10h14', 'M7 16v3M17 16v3', 'M8 13h.01M16 13h.01'],
  food: ['M4 12h16a8 8 0 0 1-16 0Z', 'M8 8c0-1.5 1-2 1-3.5M12 8c0-1.5 1-2 1-3.5M16 8c0-1.5 1-2 1-3.5'],
  health: ['M9 3h6v6h6v6h-6v6H9v-6H3V9h6Z'],
  sports: ['M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18Z', 'M12 7.5 15.5 10l-1.3 4h-4.4L8.5 10Z', 'M12 3v4.5M21 10l-5.5 0M3 10h5.5M7 19.5l2.8-5.5M17 19.5 14.2 14'],
  dua: ['M8 20v-6L5 9.5a1.5 1.5 0 0 1 2.5-1.7L10 11V4.5a1.5 1.5 0 0 1 3 0V12', 'M16 20v-6l3-4.5a1.5 1.5 0 0 0-2.5-1.7L14 11'],
  lightbulb: ['M9 18h6M10 21h4', 'M12 3a6 6 0 0 0-3.5 10.9c.6.5 1 1.2 1 2.1h5c0-.9.4-1.6 1-2.1A6 6 0 0 0 12 3Z'],
  microscope: ['M6 21h12', 'M9 17h6', 'M10 4l4 0 0 8-4 0Z', 'M12 12v5', 'M17 13a5 5 0 0 1-5 4'],
  chat: ['M4 5h16v11H9l-5 4Z', 'M8 9h8M8 12h5'],
  tree: ['M12 21v-6', 'M12 3 6 11h3l-3 4h12l-3-4h3Z'],
  water: ['M12 3s6 6.5 6 11a6 6 0 0 1-12 0c0-4.5 6-11 6-11Z'],
  bank: ['M3 9.5 12 4l9 5.5', 'M5 10v8M9.5 10v8M14.5 10v8M19 10v8', 'M3 20h18'],
  chart: ['M4 20V4', 'M4 20h16', 'M8 16v-4M12 16V8M16 16v-6'],
  flag: ['M5 21V4', 'M5 4h11l-2 4 2 4H5'],
}

export const CAMPUS_ICON_KEYS = Object.keys(P)

export const CAMPUS_ICON_LABELS = {
  quran: ['কুরআন', 'Quran'], book: ['কিতাব', 'Book'], star: ['চাঁদ-তারা', 'Crescent & star'], moon: ['চাঁদ', 'Moon'],
  mosque: ['মসজিদ', 'Mosque'], house: ['বাড়ি', 'Home'], hostel: ['হোস্টেল', 'Hostel'], users: ['শিক্ষার্থী', 'People'],
  family: ['অভিভাবক', 'Family'], graduation: ['ফলাফল/সনদ', 'Graduation'], computer: ['কম্পিউটার', 'Computer'], globe: ['বিশ্ব', 'Globe'],
  heart: ['যত্ন', 'Care'], shield: ['নিরাপত্তা', 'Safety'], clock: ['সময়', 'Time'], calendar: ['রুটিন', 'Calendar'],
  award: ['পুরস্কার', 'Award'], certificate: ['সার্টিফিকেট', 'Certificate'], library: ['লাইব্রেরি', 'Library'], pen: ['লেখা', 'Writing'],
  bus: ['যাতায়াত', 'Transport'], food: ['খাবার', 'Meals'], health: ['স্বাস্থ্য', 'Health'], sports: ['খেলাধুলা', 'Sports'],
  dua: ['দোয়া', 'Dua'], lightbulb: ['মেধা', 'Ideas'], microscope: ['বিজ্ঞান', 'Science'], chat: ['আলোচনা', 'Discussion'],
  tree: ['পরিবেশ', 'Nature'], water: ['ওযু/পানি', 'Water'], bank: ['প্রতিষ্ঠান', 'Institution'], chart: ['অগ্রগতি', 'Progress'], flag: ['পতাকা', 'Flag'],
}

export function CampusIcon({ name, className = '' }) {
  const paths = P[name] || P.book
  return (
    <svg className={className} viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.7" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
      {paths.map((d, i) => <path key={i} d={d} />)}
    </svg>
  )
}

/** Visual icon picker: grid of previews, current one highlighted. */
export function CampusIconPicker({ value, onChange, lang }) {
  return (
    <div className="campus-icon-picker" role="radiogroup" aria-label={lang === 'bn' ? 'আইকন বাছাই' : 'Choose icon'}>
      {CAMPUS_ICON_KEYS.map((key) => {
        const [bn, en] = CAMPUS_ICON_LABELS[key] || [key, key]
        const label = lang === 'bn' ? bn : en
        return (
          <button key={key} type="button" role="radio" aria-checked={value === key} title={label} aria-label={label}
            className={`campus-icon-option${value === key ? ' is-selected' : ''}`} onClick={() => onChange(key)}>
            <CampusIcon name={key} />
          </button>
        )
      })}
    </div>
  )
}
