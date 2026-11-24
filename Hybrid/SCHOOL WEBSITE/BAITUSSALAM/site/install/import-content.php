<?php
/**
 * Re-import CMS content from install/academy-content.json and seed-media/.
 * Run after a fresh install, or later when a cleaned export is ready:
 *   php install/import-content.php
 * Optional: php install/import-content.php /path/to/academy-content.json
 * Does not change admin users, submissions, or existing donation accounts.
 */
declare(strict_types=1);

require_once __DIR__ . '/lib.php';

if (PHP_SAPI !== 'cli') {
  http_response_code(403);
  header('Content-Type: text/plain; charset=utf-8');
  echo "Run this script from the command line: php install/import-content.php\n";
  exit(1);
}

$configFile = safa_config_file();
if (!is_file($configFile)) {
  fwrite(STDERR, "Site is not installed (missing api/config.json).\n");
  exit(1);
}

$jsonPath = $argv[1] ?? (__DIR__ . '/academy-content.json');
if (!is_file($jsonPath)) {
  fwrite(STDERR, "Content file not found: $jsonPath\n");
  exit(1);
}

$seed = json_decode(file_get_contents($jsonPath), true, 512, JSON_THROW_ON_ERROR);
$config = json_decode(file_get_contents($configFile), true, 512, JSON_THROW_ON_ERROR);
$port = $config['db_port'] ?? '3306';
$pdo = new PDO(
  "mysql:host={$config['db_host']};port={$port};dbname={$config['db_name']};charset=utf8mb4",
  $config['db_user'],
  $config['db_pass'],
  [PDO::ATTR_ERRMODE => PDO::ERRMODE_EXCEPTION, PDO::MYSQL_ATTR_INIT_COMMAND => 'SET NAMES utf8mb4 COLLATE utf8mb4_unicode_ci']
);

if (!empty($seed['menus'])) {
  safa_setting($pdo, 'site_menus', json_encode($seed['menus'], JSON_UNESCAPED_UNICODE));
}
if (!empty($seed['cmsPages'])) {
  safa_setting($pdo, 'cms_pages', json_encode($seed['cmsPages'], JSON_UNESCAPED_UNICODE));
}
if (isset($seed['gallery']) && is_array($seed['gallery'])) {
  safa_setting($pdo, 'footer_gallery', json_encode($seed['gallery'], JSON_UNESCAPED_UNICODE));
}
if (isset($seed['videos']) && is_array($seed['videos'])) {
  safa_setting($pdo, 'videos', json_encode($seed['videos'], JSON_UNESCAPED_UNICODE));
}
if (!empty($seed['hero'])) {
  safa_setting($pdo, 'hero_slides', json_encode($seed['hero'], JSON_UNESCAPED_UNICODE));
}
if (!empty($seed['pages'])) {
  safa_setting($pdo, 'site_pages', json_encode($seed['pages'], JSON_UNESCAPED_UNICODE));
}
if (!empty($seed['homeIntro'])) {
  safa_setting($pdo, 'home_intro', json_encode($seed['homeIntro'], JSON_UNESCAPED_UNICODE));
}

# Upsert imported posts by id.
if (!empty($seed['posts']) && is_array($seed['posts'])) {
  $cols = $pdo->query('SHOW COLUMNS FROM posts')->fetchAll(PDO::FETCH_COLUMN);
  $hasCreated = in_array('created_at', $cols, true);
  $find = $pdo->prepare('SELECT id FROM posts WHERE id = ?');
  $insert = $pdo->prepare($hasCreated
    ? 'INSERT INTO posts (id, title, category, image, excerpt, body, created_at) VALUES (?,?,?,?,?,?,?)'
    : 'INSERT INTO posts (id, title, category, image, excerpt, body) VALUES (?,?,?,?,?,?)');
  $update = $pdo->prepare('UPDATE posts SET title=?, category=?, image=?, excerpt=?, body=? WHERE id=?');
  $count = 0;
  foreach ($seed['posts'] as $post) {
    $find->execute([$post['id']]);
    if ($find->fetchColumn()) {
      $update->execute([$post['title'], $post['category'] ?? '', $post['image'] ?? '', $post['excerpt'] ?? '', $post['body'] ?? '', $post['id']]);
    } else {
      $row = [$post['id'], $post['title'], $post['category'] ?? '', $post['image'] ?? '', $post['excerpt'] ?? '', $post['body'] ?? ''];
      if ($hasCreated) {
        $row[] = !empty($post['created_at']) ? $post['created_at'] : date('Y-m-d H:i:s');
      }
      $insert->execute($row);
    }
    $count++;
  }
  echo "Posts upserted: $count\n";
}

safa_seed_imported_content($pdo, $seed);
safa_copy_seed_media();
echo "Imported menus, pages, gallery, hero, introduction and media from " . basename($jsonPath) . "\n";
