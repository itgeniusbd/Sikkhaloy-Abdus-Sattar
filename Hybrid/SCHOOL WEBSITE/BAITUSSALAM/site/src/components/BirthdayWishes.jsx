import PeopleCarousel from './PeopleCarousel.jsx'
import PersonBranch from './PersonBranch.jsx'
import PublicPeopleStatus from './PublicPeopleStatus.jsx'
import {useLang} from '../context/LanguageContext.jsx'
function WishCard({ person, rollLabel }) {
  const role = [person.title, person.meta ? `${rollLabel || ''} ${person.meta}`.trim() : '']
    .filter(Boolean)
    .join(' · ')
  return (
    <article className="wish-card">
      <div className="wish-stage">
        <span className="wish-balloon is-teal" aria-hidden="true" />
        <span className="wish-balloon is-silver" aria-hidden="true" />
        <p className="wish-script">
          Happy
          <br />
          Birthday
        </p>
        <div className="wish-hex">
          <div className="wish-photo">
            {person.photoUrl ? (
              <img src={person.photoUrl} alt={person.name} />
            ) : (
              <span>{person.name.slice(0, 1)}</span>
            )}
          </div>
        </div>
      </div>
      <h3>{person.name}</h3>
      {role ? <p className="wish-role">{role}</p> : null}<PersonBranch person={person}/>
    </article>
  )
}

export default function BirthdayWishes({people=[],status='ok',eyebrow,title,rollLabel}){const {lang}=useLang();if(status==='none')return null;return <section className="section birthday-block"><div className="container">{eyebrow&&<p className="eyebrow">{eyebrow}</p>}<h2 className="section-title">{title}</h2><PublicPeopleStatus status={status}/>{people.length?<PeopleCarousel birthday people={people} renderCard={person=><WishCard person={person} rollLabel={rollLabel}/>}/>:status==='ok'?<p className="empty">{lang==='bn'?'আজ জন্মদিনের কোনো শিক্ষার্থীর তথ্য নেই।':'No student birthdays are listed today.'}</p>:null}</div></section>}
