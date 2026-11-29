<?php
function alfouad_check_multipart_limit(): void {
 if (strtoupper($_SERVER['REQUEST_METHOD'] ?? 'GET') !== 'POST' || stripos($_SERVER['CONTENT_TYPE'] ?? '', 'multipart/form-data') !== 0) return;
 $raw=trim((string)ini_get('post_max_size'));if(!preg_match('/^(\d+(?:\.\d+)?)\s*([KMG]?)$/i',$raw,$m))return;
 $units=[''=>1,'K'=>1024,'M'=>1048576,'G'=>1073741824];$limit=(int)((float)$m[1]*$units[strtoupper($m[2]??'')]);
 if($limit>0&&(int)($_SERVER['CONTENT_LENGTH']??0)>$limit){http_response_code(413);header('Content-Type: application/json; charset=utf-8');echo json_encode(['ok'=>false,'error'=>'Upload request exceeds PHP post_max_size ('.$raw.'). Choose smaller files.']);exit;}
}
