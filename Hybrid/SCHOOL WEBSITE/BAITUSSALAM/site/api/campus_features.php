<?php
// Campus life cards ("ক্যাম্পাসে শিক্ষার্থীরা যা পায়"). Stored as JSON in the existing `settings` table
// (key campus_features). No schema change: absent key = defaults; saved empty list = section hidden.
const CAMPUS_HEADER_KEYS=['eyebrowBn','eyebrowEn','titleBn','titleEn'];
const CAMPUS_FEATURE_ICONS=['quran','book','star','house','mosque','users','heart','library','graduation','globe','bank','chart','computer','clock','shield','hostel','family','calendar','award','certificate','pen','bus','food','health','sports','dua','lightbulb','microscope','chat','tree','water','flag','moon'];
function campus_features_is_legacy_short($saved){
  if(!is_array($saved)||!isset($saved['items'])||!is_array($saved['items']))return false;
  $want=['হিফজুল কুরআন','কিতাব বিভাগ','নূরানী শিক্ষা','আবাসিক ব্যবস্থা','আখলাক ও নৈতিক শিক্ষা','শিক্ষার্থী যত্ন ও অভিভাবক যোগাযোগ'];
  $have=[];
  foreach($saved['items'] as $it){ if(!is_array($it))return false; $have[]=(string)($it['titleBn']??''); }
  sort($want, SORT_STRING);
  sort($have, SORT_STRING);
  return $have===$want;
}
function campus_features_defaults(){return json_decode(file_get_contents(__DIR__.'/campus_features_defaults.json'),true,512,JSON_THROW_ON_ERROR);}
function campus_features_load($pdo){
  $q=$pdo->prepare('SELECT setting_value FROM settings WHERE setting_key = ?');$q->execute(['campus_features']);$raw=$q->fetchColumn();
  if($raw===false||$raw===null||$raw==='')return campus_features_defaults();
  $saved=json_decode($raw,true);
  $def=campus_features_defaults();
  if(!is_array($saved)||!isset($saved['items'])||!is_array($saved['items']))return $def;
  if(campus_features_is_legacy_short($saved)){campus_features_save($pdo,$def);return $def;}
  $out=['items'=>array_values($saved['items'])];
  foreach(CAMPUS_HEADER_KEYS as $k)$out[$k]=(isset($saved[$k])&&is_string($saved[$k]))?$saved[$k]:$def[$k];
  return $out;
}
function campus_features_validate($body){
  if(!is_array($body)||!isset($body['items'])||!is_array($body['items']))throw new InvalidArgumentException('Invalid campus features');
  if(count($body['items'])>24)throw new InvalidArgumentException('At most 24 campus cards');
  $out=[];$seen=[];
  foreach(array_values($body['items']) as $i=>$it){
    if(!is_array($it))throw new InvalidArgumentException('Invalid campus card');
    $row=[];
    foreach(['titleBn'=>160,'titleEn'=>160,'descBn'=>800,'descEn'=>800,'link'=>300] as $k=>$max){
      $v=$it[$k]??'';if(!is_string($v)||!mb_check_encoding($v,'UTF-8')||mb_strlen($v,'UTF-8')>$max||preg_match('/[\x00-\x08\x0B\x0C\x0E-\x1F]/',$v))throw new InvalidArgumentException('Invalid or too long campus field: '.$k);
      $row[$k]=trim($v);
    }
    if($row['titleBn']===''&&$row['titleEn']==='')throw new InvalidArgumentException('Each campus card needs a title (card '.($i+1).')');
    if($row['link']!==''&&!preg_match('#^(/[^\s]*|https?://[^\s]+)$#',$row['link']))throw new InvalidArgumentException('Card link must start with / or http(s):// (card '.($i+1).')');
    $icon=(string)($it['icon']??'book');$row['icon']=preg_match('/^[a-z0-9-]{1,30}$/',$icon)?$icon:'book';
    $id=(string)($it['id']??'');if(!preg_match('/^[a-zA-Z0-9_-]{1,40}$/',$id)||isset($seen[$id]))$id='c'.substr(bin2hex(random_bytes(6)),0,10);
    $seen[$id]=true;$row['id']=$id;
    $out[]=['id'=>$row['id'],'icon'=>$row['icon'],'titleBn'=>$row['titleBn'],'titleEn'=>$row['titleEn'],'descBn'=>$row['descBn'],'descEn'=>$row['descEn'],'link'=>$row['link']];
  }
  $res=['items'=>$out];
  $def=campus_features_defaults();foreach(CAMPUS_HEADER_KEYS as $k){$v=array_key_exists($k,$body)?$body[$k]:$def[$k];if(!is_string($v)||!mb_check_encoding($v,'UTF-8')||mb_strlen($v,'UTF-8')>200||preg_match('/[\x00-\x1F]/',$v))throw new InvalidArgumentException('Invalid or too long campus heading: '.$k);$res[$k]=trim($v);}
  return $res;
}
function campus_features_save($pdo,$value){$q=$pdo->prepare('INSERT INTO settings (setting_key, setting_value) VALUES (?, ?) ON DUPLICATE KEY UPDATE setting_value = VALUES(setting_value)');$q->execute(['campus_features',json_encode($value,JSON_UNESCAPED_UNICODE|JSON_THROW_ON_ERROR)]);return $value;}
function campus_features_reset($pdo){$pdo->prepare('DELETE FROM settings WHERE setting_key = ?')->execute(['campus_features']);return campus_features_defaults();}
