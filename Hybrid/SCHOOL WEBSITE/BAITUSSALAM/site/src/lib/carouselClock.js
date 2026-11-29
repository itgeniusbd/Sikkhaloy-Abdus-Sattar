export function createCarouselClock({advance,delay=6500,setTimer=setTimeout,clearTimer=clearTimeout}){
 let timer=null,generation=0,enabled=false,paused=false,held=false,disposed=false
 function clear(){generation++;if(timer!==null)clearTimer(timer);timer=null}
 function arm(){clear();if(disposed||!enabled||paused||held)return;const version=generation;timer=setTimer(()=>{timer=null;if(disposed||version!==generation||paused||held)return;advance();arm()},delay)}
 return{setEnabled(value){enabled=Boolean(value);arm()},setPaused(value){paused=Boolean(value);arm()},setHeld(value){const next=Boolean(value);if(next===held)return;held=next;arm()},reset:arm,dispose(){disposed=true;clear()},pending(){return timer!==null}}
}
