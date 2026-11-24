<?php
function alfouad_youtube_id($value) {
 if(!is_string($value)||strlen($value)>2048)return '';
 $u=parse_url(trim($value));if(!$u||strtolower($u['scheme']??'')!=='https'||isset($u['user'])||isset($u['pass'])||(isset($u['port'])&&$u['port']!==443))return '';
 $h=strtolower($u['host']??'');$p=$u['path']??'';$id='';
 if(in_array($h,['youtu.be','www.youtu.be'],true)&&preg_match('#^/([A-Za-z0-9_-]{11})$#D',$p,$m))$id=$m[1];
 elseif(in_array($h,['youtube.com','www.youtube.com','m.youtube.com','youtube-nocookie.com','www.youtube-nocookie.com'],true)){
 if($p==='/watch'&&strpos($h,'nocookie')===false){$query=$u['query']??'';$count=0;foreach(explode('&',$query) as $pair){if(rawurldecode(explode('=',$pair,2)[0])==='v')$count++;}if($count!==1)return '';parse_str($query,$q);$id=$q['v']??'';}
 elseif(preg_match('#^/embed/([A-Za-z0-9_-]{11})$#D',$p,$m))$id=$m[1];
 }
 return is_string($id)&&preg_match('/^[A-Za-z0-9_-]{11}$/D',$id)?$id:'';
}