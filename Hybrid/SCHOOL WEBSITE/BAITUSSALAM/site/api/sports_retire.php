<?php
function baitussalam_is_sports_key($value){
  $raw=trim((string)$value);
  if($raw==='') return false;
  $key=strtolower($raw);
  return in_array($key, ['sports','sport'], true) || $raw==='খেলাধুলা';
}

function baitussalam_sports_news_category($value){
  return baitussalam_is_sports_key($value)?'News':$value;
}

function baitussalam_sports_path($path){
  $raw=trim((string)$path);
  if($raw==='') return false;
  $parts=parse_url($raw);
  $pathname=strtolower(rtrim((string)($parts['path'] ?? $raw), '/'));
  if(preg_match('#(?:^|/)p/sports$#', $pathname) || preg_match('#(?:^|/)sports$#', $pathname)) return true;
  parse_str((string)($parts['query'] ?? ''), $query);
  return baitussalam_is_sports_key($query['category'] ?? '');
}

function baitussalam_sports_item($item){
  if(!is_array($item)) return false;
  foreach(['id','slug','type','label','labelBn','title','titleBn'] as $key){
    if(baitussalam_is_sports_key($item[$key] ?? '')) return true;
  }
  foreach(['href','url','path','to'] as $key){
    if(baitussalam_sports_path((string)($item[$key] ?? ''))) return true;
  }
  return false;
}

function baitussalam_sports_strip_menus($menus){
  if(!is_array($menus)) return [];
  $out=[];
  foreach($menus as $item){
    if(!is_array($item) || baitussalam_sports_item($item)) continue;
    if(!empty($item['children']) && is_array($item['children'])){
      $item['children']=baitussalam_sports_strip_menus($item['children']);
    }
    $out[]=$item;
  }
  return $out;
}

function baitussalam_sports_strip_pages($pages){
  if(!is_array($pages)) return [];
  foreach(array_keys($pages) as $slug){
    if(baitussalam_is_sports_key($slug)) unset($pages[$slug]);
  }
  return $pages;
}

function baitussalam_sports_retire($pdo){
  $changed=['posts'=>0,'menus'=>false,'pages'=>false];
  try{
    $rows=$pdo->query('SELECT id, category FROM posts')->fetchAll(PDO::FETCH_ASSOC);
    $up=$pdo->prepare('UPDATE posts SET category=? WHERE id=?');
    foreach($rows as $row){
      if(baitussalam_is_sports_key($row['category'] ?? '')){
        $up->execute(['News', $row['id']]);
        $changed['posts']++;
      }
    }
  }catch(Throwable $e){}

  try{
    $raw=$pdo->query("SELECT setting_value FROM settings WHERE setting_key = 'site_menus'")->fetchColumn();
    $menus=$raw?json_decode((string)$raw,true):[];
    if(is_array($menus)){
      $next=baitussalam_sports_strip_menus($menus);
      if($next!==$menus){
        $q=$pdo->prepare("INSERT INTO settings (setting_key, setting_value) VALUES ('site_menus', ?) ON DUPLICATE KEY UPDATE setting_value=VALUES(setting_value)");
        $q->execute([json_encode($next, JSON_UNESCAPED_UNICODE)]);
        $changed['menus']=true;
      }
    }
  }catch(Throwable $e){}

  try{
    $raw=$pdo->query("SELECT setting_value FROM settings WHERE setting_key = 'cms_pages'")->fetchColumn();
    $pages=$raw?json_decode((string)$raw,true):[];
    if(is_array($pages)){
      $next=baitussalam_sports_strip_pages($pages);
      if($next!==$pages){
        $q=$pdo->prepare("INSERT INTO settings (setting_key, setting_value) VALUES ('cms_pages', ?) ON DUPLICATE KEY UPDATE setting_value=VALUES(setting_value)");
        $q->execute([json_encode($next, JSON_UNESCAPED_UNICODE)]);
        $changed['pages']=true;
      }
    }
  }catch(Throwable $e){}

  return $changed;
}
