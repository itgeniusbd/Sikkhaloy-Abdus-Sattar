<?php
// Public, read-only, stats-only projection. Never return person/photo lists or credentials.
function alfouad_branch_stats(array $config, ?callable $fetch = null) {
  $rows=$config['branches']??[];
  if (!$rows && (int)($config['school_id']??0)>0) $rows=[['schoolId'=>(int)$config['school_id']]];
  $branches=[];$seen=[];
  foreach($rows as $row){$id=(int)($row['schoolId']??0);if($id<=0||isset($seen[$id])||($row['enabled']??true)===false)continue;$seen[$id]=true;
    $branch=['schoolId'=>$id,'label'=>'Institution '.$id,'status'=>'unavailable','students'=>null,'teachers'=>null,'staff'=>null,'session'=>null,'source'=>null];
    $allManual=count(array_filter(['students','teachers','staff'],fn($k)=>isset($row['manualCounts'][$k])&&$row['manualCounts'][$k]!==''))===3;
    foreach($allManual?[]:['website','institutes']as$route){$url='https://hybridapi.sikkhaloy.com/api/public/'.$route.'/'.$id;
      if($fetch){[$status,$data]=$fetch($url);}else{$body='';$ch=curl_init($url);curl_setopt_array($ch,[CURLOPT_FOLLOWLOCATION=>false,CURLOPT_CONNECTTIMEOUT=>6,CURLOPT_TIMEOUT=>12,CURLOPT_HTTPHEADER=>['Accept: application/json'],CURLOPT_SSL_VERIFYPEER=>true,CURLOPT_PROTOCOLS=>CURLPROTO_HTTPS,CURLOPT_WRITEFUNCTION=>function($ch,$part)use(&$body){if(strlen($body)+strlen($part)>5242880)return 0;$body.=$part;return strlen($part);}]);$ok=curl_exec($ch);$status=(int)curl_getinfo($ch,CURLINFO_RESPONSE_CODE);curl_close($ch);$data=$ok!==false?json_decode($body,true):null;unset($body);}
      if(in_array($status,[401,403],true)){$branch['status']='authorization_required';break;}
      if($status!==200||!is_array($data))continue;
      $stats=$data['stats']??$data['Stats']??null;if(!is_array($stats))continue;
      foreach(['students','teachers','staff']as$key){$v=$stats[$key]??$stats[ucfirst($key)]??null;if((is_int($v)||is_string($v))&&preg_match('/^\d+$/',(string)$v))$branch[$key]=(int)$v;}
      $year=$stats['educationYear']??$stats['EducationYear']??null;if(is_string($year)&&trim($year)!=='')$branch['session']=trim($year);
      $school=$data['school']??$data['School']??[];$name=$school['schoolName']??$school['SchoolName']??null;if(is_string($name))$branch['sourceName']=substr($name,0,200);
      $branch['classCount']=is_array($stats['classes']??null)?count($stats['classes']):null;
      $sess=$stats['sessions']??$stats['Sessions']??null;if(is_array($sess)&&$sess){$mapped=[];foreach($sess as $s){if(!is_array($s))continue;$mapped[]=['educationYearId'=>(int)($s['educationYearId']??$s['EducationYearId']??0),'educationYear'=>trim((string)($s['educationYear']??$s['EducationYear']??'')),'students'=>(int)($s['students']??$s['Students']??0),'classCount'=>is_array($s['classes']??$s['Classes']??null)?count($s['classes']??$s['Classes']):0];}$branch['sessions']=$mapped;}
      $branch['source']=$url;$branch['status']=count(array_filter([$branch['students'],$branch['teachers'],$branch['staff']],fn($v)=>$v!==null))===3?'ok':'incomplete';break;
    }$branches[]=$branch;
  }
  $all=count($branches)>0&&count(array_filter($branches,fn($b)=>$b['status']==='ok'))===count($branches);
  $years=array_unique(array_column($branches,'session'));$comparable=$all&&count($years)===1&&reset($years)!==null;
  $total=null;if($comparable){$total=[];foreach(['students','teachers','staff']as$key)$total[$key]=array_sum(array_column($branches,$key));}
  return ['mode'=>count($branches)>1?'multiple':(count($branches)===1?'single':'none'),'branches'=>$branches,'total'=>count($branches)>1?$total:null,'totalStatus'=>count($branches)===1?'not_applicable':($comparable?'complete':'withheld'),'session'=>$comparable?reset($years):null,'updatedAt'=>gmdate('c'),'definition'=>'Sum of school enrollment/employment records, not distinct people. Active-year selection falls back to latest year; legacy employee count fallback may include inactive records. Deployed source definitions must be confirmed.'];
}
