<?php
function save_upload($file, $dir, $urlBase) {
  $error=(int)($file['error']??UPLOAD_ERR_NO_FILE);
  if($error!==UPLOAD_ERR_OK)send(['error'=>'Image upload failed (PHP code '.$error.'). Upload limit: '.ini_get('upload_max_filesize').'; request limit: '.ini_get('post_max_size').'.'],400);
  $ext=strtolower(pathinfo($file['name']??'',PATHINFO_EXTENSION));
  $allowed=['jpg'=>'image/jpeg','jpeg'=>'image/jpeg','png'=>'image/png','webp'=>'image/webp','gif'=>'image/gif'];
  if(!isset($allowed[$ext]))send(['error'=>'Use JPG, PNG, WebP or GIF images.'],400);
  $tmp=$file['tmp_name']??'';
  if(!$tmp||!is_uploaded_file($tmp))send(['error'=>'A valid uploaded image file is required.'],400);
  $info=@getimagesize($tmp);
  if(!$info||($info['mime']??'')!==$allowed[$ext])send(['error'=>'Image contents do not match the selected file type.'],400);
  $cfg=$GLOBALS['config']??[];
  if(is_array($cfg)&&cloudinary_configured($cfg)){
    $url=cloudinary_upload_file($tmp,$file['name'],cloudinary_folder_from_url_base($urlBase),$cfg);
    if($url)return $url;
  }
  if(!is_dir($dir)&&!@mkdir($dir,0775,true))send(['error'=>'Image destination could not be created.'],500);
  if(!is_writable($dir))send(['error'=>'Image destination is not writable.'],500);
  $name=bin2hex(random_bytes(16)).'.'.$ext;
  if(!move_uploaded_file($tmp,$dir.'/'.$name))send(['error'=>'Image could not be stored; previous content was not saved.'],500);
  return rtrim($urlBase,'/').'/'.$name;
}
