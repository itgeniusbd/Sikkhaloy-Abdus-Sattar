<?php

function safa_root()
{
  return dirname(__DIR__);
}

function safa_lock_file()
{
  return safa_root() . '/install.lock';
}

function safa_config_file()
{
  return safa_root() . '/api/config.json';
}

function safa_is_installed()
{
  return is_file(safa_lock_file()) && is_file(safa_config_file());
}

function safa_json_input()
{
  $raw = file_get_contents('php://input');
  $data = json_decode($raw, true);
  return is_array($data) ? $data : [];
}

function safa_send($data, $code = 200)
{
  http_response_code($code);
  header('Content-Type: application/json; charset=utf-8');
  echo json_encode($data, JSON_UNESCAPED_UNICODE);
  exit;
}

function safa_safe_name($value)
{
  $value = trim((string) $value);
  if (!preg_match('/^[A-Za-z0-9_\-]{1,64}$/', $value)) {
    return '';
  }
  return $value;
}

function safa_is_built_site()
{
  $html = safa_root() . '/index.html';
  if (!is_file($html)) {
    $html = safa_root() . '/app.html';
  }
  if (!is_file($html)) {
    return false;
  }
  $contents = file_get_contents($html);
  return $contents !== false && strpos($contents, '/src/main.jsx') === false;
}

function safa_requirements()
{
  $root = safa_root();
  $phpOk = version_compare(PHP_VERSION, '8.1.0', '>=');
  $checks = [
    [
      'id' => 'php',
      'label' => 'PHP 8.1+',
      'ok' => $phpOk,
      'detail' => 'PHP ' . PHP_VERSION,
    ],
    [
      'id' => 'pdo',
      'label' => 'PDO MySQL',
      'ok' => class_exists('PDO') && in_array('mysql', PDO::getAvailableDrivers(), true),
      'detail' => class_exists('PDO') ? 'Available' : 'Missing',
    ],
    [
      'id' => 'json',
      'label' => 'JSON',
      'ok' => function_exists('json_encode'),
      'detail' => function_exists('json_encode') ? 'Available' : 'Missing',
    ],
    [
      'id' => 'api',
      'label' => 'api folder writable',
      'ok' => is_dir($root . '/api') && is_writable($root . '/api'),
      'detail' => $root . '/api',
    ],
    [
      'id' => 'root',
      'label' => 'Site folder writable',
      'ok' => is_writable($root),
      'detail' => $root,
    ],
    [
      'id' => 'uploads',
      'label' => 'uploads folder',
      'ok' => true,
      'detail' => $root . '/uploads',
    ],
    [
      'id' => 'build',
      'label' => 'Website build (index.html)',
      'ok' => safa_is_built_site(),
      'detail' => safa_is_built_site()
        ? 'Built files found'
        : 'Run npm run build, then upload the dist folder',
    ],
  ];

  $uploads = $root . '/uploads';
  if (!is_dir($uploads)) {
    @mkdir($uploads, 0775, true);
  }
  $checks[5]['ok'] = is_dir($uploads) && is_writable($uploads);
  foreach(['curl'=>'cURL','mbstring'=>'mbstring','fileinfo'=>'Fileinfo']as$ext=>$label)$checks[]=['id'=>$ext,'label'=>$label,'ok'=>extension_loaded($ext),'detail'=>extension_loaded($ext)?'Available':'Missing'];

  $ready = true;
  foreach ($checks as $check) {
    if (!$check['ok'] && $check['id'] !== 'build') {
      $ready = false;
    }
  }

  return [
    'ready' => $ready,
    'php' => PHP_VERSION,
    'checks' => $checks,
    'built' => safa_is_built_site(),
  ];
}

function safa_pdo($host, $user, $pass, $name = '', $port = '3306')
{
  $port = $port !== '' ? $port : '3306';
  $dsn = "mysql:host={$host};port={$port};charset=utf8mb4";
  if ($name !== '') {
    $dsn .= ';dbname=' . $name;
  }
  return new PDO($dsn, $user, $pass, [
    PDO::ATTR_ERRMODE => PDO::ERRMODE_EXCEPTION,
    PDO::MYSQL_ATTR_INIT_COMMAND => 'SET NAMES utf8mb4 COLLATE utf8mb4_unicode_ci',
  ]);
}

function safa_test_db($input)
{
  $host = trim($input['db_host'] ?? 'localhost');
  $port = trim($input['db_port'] ?? '3306');
  $name = safa_safe_name($input['db_name'] ?? '');
  $user = trim($input['db_user'] ?? '');
  $pass = (string) ($input['db_pass'] ?? '');
  $create = !empty($input['create_db']);

  if ($host === '' || $user === '' || $name === '') {
    return ['ok' => false, 'error' => 'Host, database name, and username are required.'];
  }

  try {
    $pdo = safa_pdo($host, $user, $pass, '', $port);
  } catch (Throwable $e) {
    return ['ok' => false, 'error' => 'Could not connect to MySQL: ' . $e->getMessage()];
  }

  try {
    if ($create) {
      $pdo->exec('CREATE DATABASE IF NOT EXISTS `' . str_replace('`', '', $name) . '` DEFAULT CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci');
    }
    $pdo->exec('USE `' . str_replace('`', '', $name) . '`');
  } catch (Throwable $e) {
    return ['ok' => false, 'error' => 'Database not found. Create it in cPanel or tick “Create database”. ' . $e->getMessage()];
  }

  return ['ok' => true, 'message' => 'Database connection successful.'];
}

function safa_create_tables(PDO $pdo)
{
  $sql = [
    'CREATE TABLE IF NOT EXISTS users (
      id INT AUTO_INCREMENT PRIMARY KEY,
      username VARCHAR(80) NOT NULL UNIQUE,
      password_hash VARCHAR(255) NOT NULL,
      role VARCHAR(20) NOT NULL DEFAULT \'admin\',
      display_name VARCHAR(120) NOT NULL DEFAULT \'\',
      designation VARCHAR(160) NOT NULL DEFAULT \'\',
      photo VARCHAR(255) NOT NULL DEFAULT \'\',
      permissions TEXT,
      active TINYINT NOT NULL DEFAULT 1,
      created_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP
    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci',
    'CREATE TABLE IF NOT EXISTS tokens (
      token VARCHAR(80) PRIMARY KEY,
      user_id INT NOT NULL,
      expires_at DATETIME NOT NULL,
      FOREIGN KEY (user_id) REFERENCES users(id) ON DELETE CASCADE
    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci',
    'CREATE TABLE IF NOT EXISTS settings (
      setting_key VARCHAR(80) PRIMARY KEY,
      setting_value LONGTEXT NOT NULL
    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci',
    'CREATE TABLE IF NOT EXISTS projects (
      id VARCHAR(120) PRIMARY KEY,
      slug VARCHAR(160) NOT NULL UNIQUE,
      title VARCHAR(255) NOT NULL,
      status VARCHAR(30) NOT NULL DEFAULT "ongoing",
      deal VARCHAR(20) NOT NULL DEFAULT "buy",
      badge VARCHAR(40) DEFAULT "",
      category VARCHAR(80) DEFAULT "",
      type VARCHAR(40) DEFAULT "Apartment",
      location VARCHAR(255) DEFAULT "",
      city VARCHAR(80) DEFAULT "",
      price DECIMAL(14,2) DEFAULT 0,
      beds INT DEFAULT 0,
      baths INT DEFAULT 0,
      rooms INT DEFAULT 0,
      parking INT DEFAULT 0,
      size INT DEFAULT 0,
      image TEXT,
      gallery_json TEXT,
      description TEXT,
      features_json TEXT,
      phone VARCHAR(40) DEFAULT "",
      whatsapp VARCHAR(40) DEFAULT "",
      created_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP
    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci',
    'CREATE TABLE IF NOT EXISTS messages (
      id INT AUTO_INCREMENT PRIMARY KEY,
      name VARCHAR(120) NOT NULL,
      phone VARCHAR(40) DEFAULT "",
      email VARCHAR(160) DEFAULT "",
      address VARCHAR(255) DEFAULT "",
      message TEXT,
      created_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP
    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci',
    'CREATE TABLE IF NOT EXISTS subscribers (
      id INT AUTO_INCREMENT PRIMARY KEY,
      email VARCHAR(160) NOT NULL UNIQUE,
      created_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP
    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci',
    'CREATE TABLE IF NOT EXISTS posts (
      id VARCHAR(120) PRIMARY KEY,
      title VARCHAR(255) NOT NULL,
      category VARCHAR(80) DEFAULT "",
      image TEXT,
      excerpt TEXT,
      body TEXT,
      created_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP
    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci',
    'CREATE TABLE IF NOT EXISTS jobs (
      id INT AUTO_INCREMENT PRIMARY KEY,
      title VARCHAR(200) NOT NULL,
      title_bn VARCHAR(200) DEFAULT "",
      department VARCHAR(120) DEFAULT "",
      location VARCHAR(160) DEFAULT "",
      job_type VARCHAR(40) DEFAULT "Full-time",
      deadline VARCHAR(20) DEFAULT "",
      description TEXT,
      description_bn TEXT,
      image VARCHAR(255) DEFAULT "",
      published TINYINT NOT NULL DEFAULT 1,
      created_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP
    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci',
    'CREATE TABLE IF NOT EXISTS donation_categories (
      id INT AUTO_INCREMENT PRIMARY KEY,
      name_bn VARCHAR(200) NOT NULL DEFAULT "",
      name_en VARCHAR(200) NOT NULL DEFAULT "",
      description_bn TEXT,
      description_en TEXT,
      sort_order INT NOT NULL DEFAULT 0,
      active TINYINT NOT NULL DEFAULT 1,
      created_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP
    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci',
    'CREATE TABLE IF NOT EXISTS donation_accounts (
      id INT AUTO_INCREMENT PRIMARY KEY,
      account_type VARCHAR(20) NOT NULL DEFAULT "mobile",
      label_bn VARCHAR(160) NOT NULL DEFAULT "",
      label_en VARCHAR(160) NOT NULL DEFAULT "",
      provider VARCHAR(80) NOT NULL DEFAULT "",
      account_name VARCHAR(160) NOT NULL DEFAULT "",
      account_number VARCHAR(80) NOT NULL DEFAULT "",
      bank_name VARCHAR(160) NOT NULL DEFAULT "",
      branch_name VARCHAR(160) NOT NULL DEFAULT "",
      routing_number VARCHAR(40) NOT NULL DEFAULT "",
      instructions_bn TEXT,
      instructions_en TEXT,
      sort_order INT NOT NULL DEFAULT 0,
      active TINYINT NOT NULL DEFAULT 1,
      created_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP
    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci',
    'CREATE TABLE IF NOT EXISTS donation_submissions (
      id INT AUTO_INCREMENT PRIMARY KEY,
      category_id INT NULL,
      account_id INT NULL,
      amount DECIMAL(14,2) NOT NULL,
      donor_name VARCHAR(160) NOT NULL DEFAULT "",
      contact VARCHAR(160) NOT NULL,
      note TEXT,
      payment_method VARCHAR(40) NOT NULL DEFAULT "manual",
      payment_ref VARCHAR(80) NOT NULL DEFAULT "",
      gateway_key VARCHAR(40) NOT NULL DEFAULT "manual",
      status VARCHAR(30) NOT NULL DEFAULT "pending",
      created_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
      INDEX (category_id),
      INDEX (status),
      INDEX (created_at)
    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci',
    'CREATE TABLE IF NOT EXISTS job_applications (
      id INT AUTO_INCREMENT PRIMARY KEY,
      job_id INT NOT NULL,
      name VARCHAR(160) NOT NULL,
      phone VARCHAR(20) NOT NULL,
      email VARCHAR(160) DEFAULT "",
      address TEXT,
      education TEXT,
      experience TEXT,
      cover_letter TEXT,
      cv VARCHAR(255) DEFAULT "",
      status VARCHAR(20) NOT NULL DEFAULT "pending",
      created_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP
    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci',
  ];

  foreach ($sql as $statement) {
    $pdo->exec($statement);
  }

  try {
    $pdo->exec('ALTER TABLE settings MODIFY setting_value LONGTEXT NOT NULL');
  } catch (Throwable $e) {
    /* already TEXT */
  }
  try {
    $pdo->exec('ALTER TABLE posts ADD COLUMN created_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP');
  } catch (Throwable $e) {
    /* column exists */
  }
  require_once dirname(__DIR__) . '/api/qa.php';
  try {
    safa_qa_ensure($pdo);
  } catch (Throwable $e) {
    /* qa seed retried later */
  }
}

function safa_setting(PDO $pdo, $key, $value)
{
  $stmt = $pdo->prepare('INSERT INTO settings (setting_key, setting_value) VALUES (?, ?) ON DUPLICATE KEY UPDATE setting_value = VALUES(setting_value)');
  $stmt->execute([$key, $value]);
}

function safa_mkdirs()
{
  $root = safa_root();
  foreach (['uploads', 'uploads/projects', 'uploads/hero', 'uploads/gallery', 'uploads/posts', 'uploads/pages'] as $dir) {
    $path = $root . '/' . $dir;
    if (!is_dir($path)) {
      @mkdir($path, 0775, true);
    }
  }
}

function safa_write_config($input)
{
  $config = [
    'db_host' => trim($input['db_host'] ?? 'localhost'),
    'db_port' => trim($input['db_port'] ?? '3306') ?: '3306',
    'db_name' => safa_safe_name($input['db_name'] ?? ''),
    'db_user' => trim($input['db_user'] ?? ''),
    'db_pass' => (string) ($input['db_pass'] ?? ''),
    'school_id' => (int) ($input['school_id'] ?? 0),
    'branches' => [],
    'admission_forwarding_enabled' => false,
    'sikkhaloy_api' => rtrim((string) ($input['sikkhaloy_api'] ?? 'https://hybridapi.sikkhaloy.com'), '/'),
    'cloudinary_cloud_name' => trim((string) ($input['cloudinary_cloud_name'] ?? '')),
    'cloudinary_api_key' => trim((string) ($input['cloudinary_api_key'] ?? '')),
    'cloudinary_api_secret' => trim((string) ($input['cloudinary_api_secret'] ?? '')),
    'cloudinary_folder' => trim((string) ($input['cloudinary_folder'] ?? 'institution')) ?: 'institution',
    'sikkhaloy_website_key' => trim((string) ($input['sikkhaloy_website_key'] ?? '')),
    'sikkhaloy_allow_hosts' => trim((string) ($input['sikkhaloy_allow_hosts'] ?? '')),
  ];
  $json = json_encode($config, JSON_PRETTY_PRINT | JSON_UNESCAPED_UNICODE);
  $file = safa_config_file();
  if (file_put_contents($file, $json) === false) {
    throw new RuntimeException('Could not write api/config.json. Make the api folder writable (755 or 775).');
  }
  @chmod($file, 0600);
}

function safa_write_lock()
{
  $ok = file_put_contents(safa_lock_file(), date('c') . "\nINSTITUTION website installed\n");
  if ($ok === false) {
    throw new RuntimeException('Could not write install.lock. Make the site folder writable.');
  }
}

function safa_install($input)
{
 if(trim((string)($input['site_name']??''))==='')throw new RuntimeException('Institution name is required');
  $test = safa_test_db($input);
  if (empty($test['ok'])) {
    return $test;
  }

  $adminUser = trim($input['admin_user'] ?? 'admin');
  $adminPass = (string) ($input['admin_pass'] ?? '');
  $adminConfirm = (string) ($input['admin_pass_confirm'] ?? '');
  $siteName = trim($input['site_name'] ?? '');
  $phone = trim($input['phone'] ?? '');
  $whatsapp = trim($input['whatsapp'] ?? '88');
  $email = trim($input['email'] ?? '');
  $address = trim($input['address'] ?? '');
  $schoolId = (int) ($input['school_id'] ?? 0);
  $sikkhaloyApi = rtrim((string) ($input['sikkhaloy_api'] ?? 'https://hybridapi.sikkhaloy.com'), '/');
  $seedDemo = false;

  if ($adminUser === '' || !preg_match('/^[A-Za-z0-9_\-.]{3,40}$/', $adminUser)) {
    return ['ok' => false, 'error' => 'Admin username must be 3–40 letters, numbers, or _ - .'];
  }
  require_once dirname(__DIR__).'/api/password_policy.php';
  if(($pwError=password_policy_error($adminPass))!=='')return ['ok'=>false,'error'=>$pwError];
  if ($adminPass !== $adminConfirm) {
    return ['ok' => false, 'error' => 'Admin passwords do not match.'];
  }
  if ($siteName === '') {
    $siteName = 'Institution Website';
  }

  $host = trim($input['db_host'] ?? 'localhost');
  $port = trim($input['db_port'] ?? '3306');
  $name = safa_safe_name($input['db_name'] ?? '');
  $user = trim($input['db_user'] ?? '');
  $pass = (string) ($input['db_pass'] ?? '');

  try {
    $pdo = safa_pdo($host, $user, $pass, '', $port);
    if (!empty($input['create_db'])) {
      $pdo->exec('CREATE DATABASE IF NOT EXISTS `' . str_replace('`', '', $name) . '` DEFAULT CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci');
    }
    $pdo->exec('USE `' . str_replace('`', '', $name) . '`');

    if($pdo->query('SHOW TABLES')->fetchColumn()!==false)throw new RuntimeException('Use a new empty database. Existing databases are never overwritten.');
    safa_create_tables($pdo);
    safa_mkdirs();

    safa_setting($pdo, 'site_name', $siteName);
    safa_setting($pdo, 'phone', $phone);
    safa_setting($pdo, 'whatsapp', $whatsapp);
    safa_setting($pdo, 'email', $email);
    safa_setting($pdo, 'address', $address);
    safa_setting($pdo, 'school_id', (string) ($schoolId > 0 ? $schoolId : 0));
    safa_setting($pdo, 'theme_primary', '#2f3193');
    safa_setting($pdo, 'theme_button', '#2f3193');
    safa_setting($pdo, 'theme_menu_hover', '#02794a');
    safa_setting($pdo, 'theme_sidebar', '#1a1c5c');
    safa_setting($pdo, 'theme_menu_bg', '#25278a');
    safa_setting($pdo, 'theme_nav_bg', '#eef0f8');
    safa_setting($pdo, 'theme_brand', '#2f3193');
    safa_setting($pdo, 'theme_header_bg', '#ffffff');
    safa_setting($pdo, 'theme_header_mode', 'light');
    safa_setting($pdo, 'site_logo', '/brand/logo.png');
    safa_setting($pdo, 'site_logo_wide', '/brand/logo-wide.webp');
    safa_setting($pdo, 'play_store_url', 'https://play.google.com/store/apps/details?id=com.sikkhaloy.hybrid');
    safa_setting($pdo, 'site_name_bn', $siteName);
    safa_setting($pdo, 'site_name_en', 'Jamia Arabia Baitus Salam, Uttara, Dhaka');
    safa_setting($pdo, 'site_dialog', 'মাদানী নেসাব মাদরাসা (ইফতা পর্যন্ত) · স্থাপিত ১৯৮৩ · উত্তরা, ঢাকা');
    safa_setting($pdo, 'phone2', '02224470388');
    safa_setting($pdo, 'sikkhaloy_api', $sikkhaloyApi ?: 'https://hybridapi.sikkhaloy.com');

    $users = (int) $pdo->query('SELECT COUNT(*) FROM users')->fetchColumn();
    $hash = password_hash($adminPass, PASSWORD_BCRYPT);
    if ($users === 0) {
      $pdo->prepare('INSERT INTO users (username, password_hash, role, display_name, active) VALUES (?, ?, ?, ?, 1)')
        ->execute([$adminUser, $hash, 'admin', $adminUser]);
    } else {
      $userId = $pdo->query('SELECT id FROM users ORDER BY id ASC LIMIT 1')->fetchColumn();
      $pdo->prepare('UPDATE users SET username = ?, password_hash = ? WHERE id = ?')
        ->execute([$adminUser, $hash, $userId]);
    }

    $seed = require __DIR__ . '/seed-data.php';
    $pages = $seed['pages'];
    safa_setting($pdo,'site_menus',json_encode($seed['menus'],JSON_UNESCAPED_UNICODE));
    safa_setting($pdo,'cms_pages',json_encode($seed['cmsPages'],JSON_UNESCAPED_UNICODE));
    safa_setting($pdo,'footer_gallery',json_encode($seed['gallery'],JSON_UNESCAPED_UNICODE));
    safa_setting($pdo,'videos',json_encode($seed['videos'],JSON_UNESCAPED_UNICODE));
    $pages['about']['lead'] = $pages['about']['lead'] ?? '';
    foreach (['lead', 'leadBn', 'title', 'titleBn', 'body', 'bodyBn'] as $field) {
      if (!empty($pages['about'][$field]) && is_string($pages['about'][$field])) {
        $pages['about'][$field] = str_replace(['IISAC', 'Institution Website'], $siteName, $pages['about'][$field]);
      }
    }
    if (!empty($seed['hero']) && is_array($seed['hero'])) {
      foreach ($seed['hero'] as &$slide) {
        foreach (['eyebrow', 'title', 'text'] as $field) {
          if (!empty($slide[$field]) && is_string($slide[$field])) {
            $slide[$field] = str_replace(['IISAC', 'Institution Website'], $siteName, $slide[$field]);
          }
        }
      }
      unset($slide);
    }
    $pages['contact']['phone'] = $phone;
    $pages['contact']['whatsapp'] = $whatsapp;
    $pages['contact']['email'] = $email;
    $pages['contact']['address'] = $address;

    $heroCount = (int) $pdo->query("SELECT COUNT(*) FROM settings WHERE setting_key = 'hero_slides'")->fetchColumn();
    if ($heroCount === 0) {
      safa_setting($pdo, 'hero_slides', json_encode($seed['hero'], JSON_UNESCAPED_UNICODE));
    }

    $pageCount = (int) $pdo->query("SELECT COUNT(*) FROM settings WHERE setting_key = 'site_pages'")->fetchColumn();
    if ($pageCount === 0) {
      safa_setting($pdo, 'site_pages', json_encode($pages, JSON_UNESCAPED_UNICODE));
    }

    if ($seedDemo) {
      $projectCount = (int) $pdo->query('SELECT COUNT(*) FROM projects')->fetchColumn();
      if ($projectCount === 0) {
        $stmt = $pdo->prepare('INSERT INTO projects
          (id, slug, title, status, deal, badge, category, type, location, city, price, beds, baths, rooms, parking, size, image, gallery_json, description, features_json, phone, whatsapp)
          VALUES (?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)');
        foreach ($seed['projects'] as $p) {
          $stmt->execute([
            $p['id'],
            $p['slug'],
            $p['title'],
            $p['status'],
            $p['deal'],
            $p['badge'],
            $p['category'],
            $p['type'],
            $p['location'],
            $p['city'],
            $p['price'],
            $p['beds'],
            $p['baths'],
            $p['rooms'],
            $p['parking'],
            $p['size'],
            $p['image'],
            json_encode($p['gallery'], JSON_UNESCAPED_UNICODE),
            $p['description'],
            json_encode($p['features'], JSON_UNESCAPED_UNICODE),
            $p['phone'] ?? $phone,
            $p['whatsapp'] ?? $whatsapp,
          ]);
        }
      }

      $postCount = (int) $pdo->query('SELECT COUNT(*) FROM posts')->fetchColumn();
      if ($postCount === 0) {
        $stmt = $pdo->prepare('INSERT INTO posts (id, title, category, image, excerpt, body) VALUES (?,?,?,?,?,?)');
        foreach ($seed['posts'] as $post) {
          $stmt->execute([$post['id'], $post['title'], $post['category'], $post['image'], $post['excerpt'], $post['body']]);
        }
      }

      $footerCount = (int) $pdo->query("SELECT COUNT(*) FROM settings WHERE setting_key = 'footer_gallery'")->fetchColumn();
      if ($footerCount === 0) {
        $gallery = [];
        foreach (array_slice($seed['projects'], 0, 6) as $p) {
          $gallery[] = [
            'image' => $p['image'],
            'title' => $p['title'],
            'link' => '/gallery',
          ];
        }
        safa_setting($pdo, 'footer_gallery', json_encode($gallery, JSON_UNESCAPED_UNICODE));
      }
    }


    safa_seed_imported_content($pdo, $seed);
    safa_copy_seed_media();

    safa_write_config($input);
    safa_write_lock();
  } catch (Throwable $e) {
    return ['ok' => false, 'error' => $e->getMessage()];
  }

  return [
    'ok' => true,
    'message' => 'Installation complete.',
    'admin_user' => $adminUser,
    'site_name' => $siteName,
  ];
}


function safa_seed_imported_content(PDO $pdo, array $seed): void
{
  if (!empty($seed['homeIntro']) && is_array($seed['homeIntro'])) {
    $exists = (int) $pdo->query("SELECT COUNT(*) FROM settings WHERE setting_key = 'home_intro'")->fetchColumn();
    if ($exists === 0) {
      safa_setting($pdo, 'home_intro', json_encode($seed['homeIntro'], JSON_UNESCAPED_UNICODE));
    }
  }

  $postCount = (int) $pdo->query('SELECT COUNT(*) FROM posts')->fetchColumn();
  if ($postCount === 0 && !empty($seed['posts']) && is_array($seed['posts'])) {
    $cols = $pdo->query('SHOW COLUMNS FROM posts')->fetchAll(PDO::FETCH_COLUMN);
    $hasCreated = in_array('created_at', $cols, true);
    $sql = $hasCreated
      ? 'INSERT INTO posts (id, title, category, image, excerpt, body, created_at) VALUES (?,?,?,?,?,?,?)'
      : 'INSERT INTO posts (id, title, category, image, excerpt, body) VALUES (?,?,?,?,?,?)';
    $stmt = $pdo->prepare($sql);
    foreach ($seed['posts'] as $post) {
      $row = [
        $post['id'],
        $post['title'],
        $post['category'] ?? '',
        $post['image'] ?? '',
        $post['excerpt'] ?? '',
        $post['body'] ?? '',
      ];
      if ($hasCreated) {
        $row[] = !empty($post['created_at']) ? $post['created_at'] : date('Y-m-d H:i:s');
      }
      $stmt->execute($row);
    }
  }

  if (empty($seed['donations']) || !is_array($seed['donations'])) {
    return;
  }
  $cats = (int) $pdo->query('SELECT COUNT(*) FROM donation_categories')->fetchColumn();
  if ($cats === 0) {
    $stmt = $pdo->prepare('INSERT INTO donation_categories (name_bn, name_en, description_bn, description_en, sort_order, active) VALUES (?,?,?,?,?,1)');
    foreach ($seed['donations']['categories'] ?? [] as $i => $cat) {
      $stmt->execute([
        $cat['name_bn'] ?? '',
        $cat['name_en'] ?? '',
        $cat['description_bn'] ?? '',
        $cat['description_en'] ?? '',
        (int) ($cat['sort_order'] ?? ($i + 1)),
      ]);
    }
  }
  $accs = (int) $pdo->query('SELECT COUNT(*) FROM donation_accounts')->fetchColumn();
  if ($accs === 0) {
    $stmt = $pdo->prepare('INSERT INTO donation_accounts (account_type, label_bn, label_en, provider, account_name, account_number, bank_name, branch_name, routing_number, instructions_bn, instructions_en, sort_order, active) VALUES (?,?,?,?,?,?,?,?,?,?,?,?,?)');
    foreach ($seed['donations']['accounts'] ?? [] as $i => $a) {
      $stmt->execute([
        $a['account_type'] ?? 'bank',
        $a['label_bn'] ?? '',
        $a['label_en'] ?? '',
        $a['provider'] ?? '',
        $a['account_name'] ?? '',
        $a['account_number'] ?? '',
        $a['bank_name'] ?? '',
        $a['branch_name'] ?? '',
        $a['routing_number'] ?? '',
        $a['instructions_bn'] ?? '',
        $a['instructions_en'] ?? '',
        (int) ($a['sort_order'] ?? ($i + 1)),
        (int) ($a['active'] ?? 1),
      ]);
    }
  }
  if (!empty($seed['donations']['appeal_bn'])) {
    $exists = (int) $pdo->query("SELECT COUNT(*) FROM settings WHERE setting_key = 'donation_appeal'")->fetchColumn();
    if ($exists === 0) {
      safa_setting($pdo, 'donation_appeal', $seed['donations']['appeal_bn']);
    }
  }
}

function safa_copy_seed_media(): void
{
  $src = __DIR__ . '/seed-media';
  $dest = rtrim(safa_root(), '/\\') . '/uploads';
  if (!is_dir($src)) {
    return;
  }
  $it = new RecursiveIteratorIterator(new RecursiveDirectoryIterator($src, FilesystemIterator::SKIP_DOTS));
  foreach ($it as $file) {
    if (!$file->isFile()) {
      continue;
    }
    $rel = substr($file->getPathname(), strlen($src) + 1);
    $target = $dest . '/' . $rel;
    if (!is_dir(dirname($target))) {
      mkdir(dirname($target), 0775, true);
    }
    if (!is_file($target)) {
      copy($file->getPathname(), $target);
    }
  }
}

