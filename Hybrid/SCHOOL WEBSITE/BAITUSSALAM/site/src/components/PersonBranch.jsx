import {useLang} from '../context/LanguageContext.jsx'
export default function PersonBranch({person}){const {lang}=useLang();if(!person.showBranch)return null;const value=lang==='bn'?(person.displayNameBn||person.displayNameEn):(person.displayNameEn||person.displayNameBn);return <small className="person-branch">{value||(lang==='bn'?'প্রতিষ্ঠান ':'Institution ')+person.schoolId}</small>}
