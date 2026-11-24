import PeopleCarousel from './PeopleCarousel.jsx'
import {PersonCard} from './PeopleGrid.jsx'
export default function PeopleSlider({people=[],emptyLabel,rollLabel}){if(!people.some(p=>p?.name))return emptyLabel?<p className="empty">{emptyLabel}</p>:null;return <PeopleCarousel people={people} renderCard={person=><PersonCard person={person} rollLabel={rollLabel}/>}/>}
