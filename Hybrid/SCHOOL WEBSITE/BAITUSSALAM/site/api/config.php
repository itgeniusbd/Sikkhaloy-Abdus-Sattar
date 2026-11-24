<?php
// No credentials or school configuration are inherited. Installer creates a new config.json.
$file=__DIR__.'/config.json';
if(!is_file($file)){http_response_code(503);header('Content-Type: application/json; charset=utf-8');echo json_encode(['error'=>'Institution database is not configured. Complete fresh installation first.']);exit;}
$config=json_decode(file_get_contents($file),true);
if(!is_array($config)||empty($config['db_name'])||empty($config['db_user'])){http_response_code(503);exit('Fresh institution database configuration required.');}
return array_merge(['db_host'=>'127.0.0.1','db_port'=>3306,'db_pass'=>'','upload_dir'=>dirname(__DIR__).'/uploads','upload_url'=>'/uploads','school_id'=>0,'branches'=>[],'admission_forwarding_enabled'=>false,'sikkhaloy_api'=>'','sikkhaloy_api_local'=>'','sikkhaloy_website_key'=>'','cloudinary_cloud_name'=>'','cloudinary_api_key'=>'','cloudinary_api_secret'=>'','cloudinary_folder'=>'institution'],$config);