<?php
function institution_identity_ensure_wide_logo($pdo){
  $q=$pdo->prepare("SELECT setting_value FROM settings WHERE setting_key = ?");
  $q->execute(['site_logo_wide']);
  if($q->fetchColumn()===false){
    $ins=$pdo->prepare("INSERT INTO settings (setting_key, setting_value) VALUES (?, ?)");
    $ins->execute(['site_logo_wide','/brand/logo-wide.webp']);
  }
}
function institution_identity_ensure_play_store($pdo){
  $q=$pdo->prepare("SELECT setting_value FROM settings WHERE setting_key = ?");
  $q->execute(['play_store_url']);
  if($q->fetchColumn()===false){
    $ins=$pdo->prepare("INSERT INTO settings (setting_key, setting_value) VALUES (?, ?)");
    $ins->execute(['play_store_url','https://play.google.com/store/apps/details?id=com.sikkhaloy.hybrid']);
  }
}
function institution_identity($pdo){
  institution_identity_ensure_wide_logo($pdo);
  institution_identity_ensure_play_store($pdo);
  $out=[];
  $q=$pdo->query("SELECT setting_key, setting_value FROM settings WHERE setting_key IN ('site_name','site_name_bn','site_name_en','site_dialog','site_logo','site_logo_wide','phone2','play_store_url')");
  foreach($q->fetchAll(PDO::FETCH_ASSOC)as$r)$out[$r['setting_key']]=$r['setting_value'];
  if(!isset($out['site_logo_wide'])||trim((string)$out['site_logo_wide'])==='')$out['site_logo_wide']='/brand/logo-wide.webp';
  if(!array_key_exists('play_store_url',$out))$out['play_store_url']='https://play.google.com/store/apps/details?id=com.sikkhaloy.hybrid';
  return $out;
}

