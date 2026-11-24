import defaults from '../../api/institution_defaults.json' with {type:'json'}
export const DEFAULT_INSTITUTION = {branches:[],...defaults}
export function localizedField(row,key,lang){const first=lang==='bn'?'Bn':'En',other=lang==='bn'?'En':'Bn';return [row?.[key+first],row?.[key+other],row?.[key]].map(v=>String(v??'').trim()).find(Boolean)||''}
export function institutionName(row,lang){return localizedField(row,'displayName',lang)||((lang==='bn'?'প্রতিষ্ঠান ':'Institution ')+row.schoolId)}
