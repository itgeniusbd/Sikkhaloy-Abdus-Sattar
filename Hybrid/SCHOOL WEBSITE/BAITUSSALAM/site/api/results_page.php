<?php
function baitussalam_results_defaults(){
  $file=__DIR__.'/results_page_defaults.json';
  if(!is_file($file)) return null;
  $data=json_decode((string)file_get_contents($file),true);
  return is_array($data)?$data:null;
}

function baitussalam_results_is_legacy($page){
  if(!is_array($page)) $page=[];
  $body=(string)(($page['body']??'')."\n".($page['bodyBn']??''));
  if(str_contains($body,'[[login-results]]')||str_contains($body,'[[play-store]]')) return false;
  $hasDrive=str_contains($body,'12yktvove1MLKfH2claUaOT7vh4y-HpaO')||str_contains($body,'1Jv6Y-K-0PQhxcFBlB2uKrqz3v301tMKx');
  $hasJunk=str_contains($body,'ডাউনলোড করুন')||str_contains($body,'কুরবানীপূর্ব মাসিক পরীক্ষা')||str_contains((string)($page['leadBn']??''),'গুগল ড্রাইভে')||str_contains((string)($page['lead']??''),'গুগল ড্রাইভে');
  return $hasDrive && $hasJunk;
}

function baitussalam_results_migrate($pdo, $pages){
  if(!is_array($pages)) $pages=[];
  $defaults=baitussalam_results_defaults();
  if(!$defaults) return $pages;
  $page=is_array($pages['results']??null)?$pages['results']:[];
  if(!baitussalam_results_is_legacy($page)) return $pages;
  foreach(['lead','leadBn','body','bodyBn'] as $key){
    if(array_key_exists($key,$defaults)) $page[$key]=$defaults[$key];
  }
  $pages['results']=$page;
  $up=$pdo->prepare("INSERT INTO settings (setting_key, setting_value) VALUES ('cms_pages', ?) ON DUPLICATE KEY UPDATE setting_value=VALUES(setting_value)");
  $up->execute([json_encode($pages,JSON_UNESCAPED_UNICODE)]);
  return $pages;
}
