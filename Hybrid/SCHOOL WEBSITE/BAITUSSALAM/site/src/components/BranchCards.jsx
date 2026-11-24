import { SITE } from '../data/site.js'
import { useApp } from '../context/AppContext.jsx'
import { useLang } from '../context/LanguageContext.jsx'
import { localizedField } from '../lib/institution.js'
import { IconPin, IconPhone } from './Icons.jsx'
export default function BranchCards({showPhones=true}){const{institutionConfig,site}=useApp();const{lang}=useLang();return <section className="academy-branches" aria-label={lang==='bn'?'শাখার যোগাযোগ':'Branch contacts'}><div className="academy-branch-grid">{institutionConfig.contactBranches.filter(b=>b.titleBn||b.titleEn||b.addressBn||b.addressEn).map(b=><article className="academy-branch" key={b.id}><span className="academy-pin"><IconPin/></span><div><h3>{localizedField(b,'title',lang)}</h3><p style={{whiteSpace:'pre-line'}}>{localizedField(b,'address',lang)}</p></div></article>)}</div>{showPhones&&<div className="academy-common-phones"><span>{lang==='bn'?'যোগাযোগ':'Contact'}</span>{[site.phone,site.phone2].filter(Boolean).map(p=><a key={p} href={`tel:${p}`}><IconPhone/>{p}</a>)}</div>}</section>}
