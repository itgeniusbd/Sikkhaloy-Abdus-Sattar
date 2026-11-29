import{appBase}from'../lib/api.js'
import{useEffect,useState}from'react'
import{useLang}from'../context/LanguageContext.jsx'
import{useApp}from'../context/AppContext.jsx'
import{institutionName}from'../lib/institution.js'
export default function BranchStats({summary=false,children=null}){
 const{lang}=useLang(),{institutionConfig}=useApp(),[data,setData]=useState(null),bn=lang==='bn',text=(b,e)=>bn?b:e
 useEffect(()=>{const abort=new AbortController();fetch(appBase()+'/api/index.php?route=branch-stats',{signal:abort.signal}).then(r=>r.ok?r.json():null).then(setData).catch(()=>{});return()=>abort.abort()},[institutionConfig])
 if(!data?.branches?.length)return summary?<p className="lead full">{text('কোনো স্কুল আইডি কনফিগার করা নেই','No school ID configured')}</p>:<p>{text('পরিসংখ্যান উপলব্ধ নেই।','Statistics are unavailable.')}</p>
 if(summary)return <p className="lead full">{data.branches.length===1?'Configured school ID: ':'Configured school IDs: '}{data.branches.map(b=>institutionName(b,lang)+' ('+b.schoolId+')').join(', ')}. {text('ম্যানুয়াল সংখ্যা অ্যাডমিনের দেওয়া; স্বয়ংক্রিয় সংখ্যা শিক্ষালয় থেকে। ভিন্ন সেশন হলে মোট স্থগিত।','Manual counts are administrator-entered; automatic counts come from Sikkhaloy. Incomparable sessions withhold totals.')}</p>
 const labels={students:text('শিক্ষার্থী','Students'),teachers:text('শিক্ষক','Teachers'),staff:text('কর্মচারী','Staff')},num=v=>v===null||v===undefined?'—':v.toLocaleString(bn?'bn-BD':'en-GB'),unavailable=text('সংখ্যা অনুপলব্ধ / অসম্পূর্ণ','Counts unavailable / incomplete')
 const sessionBlock=b=>{
  const sessions=Array.isArray(b?.sessions)?b.sessions:[]
  if(sessions.length<2)return null
  return <div className="session-breakdown"><p className="session-breakdown-title">{text('সক্রিয় সেশন','Active sessions')}</p><ul>{sessions.map(s=><li key={s.educationYearId||s.educationYear}><strong>{s.educationYear||text('সেশন','Session')}</strong><span>{num(s.students)} {text('শিক্ষার্থী','students')}</span>{s.classCount!=null&&s.classCount>0?<span>· {num(s.classCount)} {text('শ্রেণি','classes')}</span>:null}</li>)}</ul></div>
 }
 if(data.branches.length===1){const b=data.branches[0];return <div>{children||<div className="stat-cards">{Object.entries({...labels,classCount:text('শ্রেণি','Classes')}).map(([key,label])=><article className="stat-card" key={key}><strong>{num(b[key])}</strong><span>{label}</span></article>)}</div>}{b.session&&<p className="stats-session">{text('সেশন','Session')}: {b.session}</p>}{sessionBlock(b)}{b.status!=='ok'&&<p>{unavailable}</p>}</div>}
 const counts=b=><dl>{Object.entries(labels).map(([key,label])=><div key={key}><dt>{label}</dt><dd>{num(b?.[key])}</dd></div>)}</dl>
 return <div className="academy-branch-stats"><div className="academy-count-grid">{data.branches.map(b=><article key={b.schoolId}><h3>{institutionName(b,lang)}</h3>{counts(b)}{sessionBlock(b)}{b.status!=='ok'&&<p>{unavailable}</p>}</article>)}<article className="academy-count-total"><h3>{text('সর্বমোট','Combined total')}</h3>{counts(data.total)}{!data.total&&<p>{text('মোট সংখ্যা এখন উপলব্ধ নেই।','Combined total is currently unavailable.')}</p>}</article></div></div>
}
