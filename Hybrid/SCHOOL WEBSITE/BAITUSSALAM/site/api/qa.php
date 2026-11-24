<?php

function safa_qa_seed_path()
{
  $candidates = [
    __DIR__ . '/qa-seed.json',
    dirname(__DIR__) . '/api/qa-seed.json',
    dirname(__DIR__) . '/install/qa-seed.json',
  ];
  foreach ($candidates as $path) {
    if (is_file($path)) {
      return $path;
    }
  }
  return '';
}

function safa_qa_ensure(PDO $pdo)
{
  $pdo->exec("CREATE TABLE IF NOT EXISTS qa_questions (
    id INT AUTO_INCREMENT PRIMARY KEY,
    imported_id INT NULL,
    name VARCHAR(160) NOT NULL,
    phone VARCHAR(80) NOT NULL DEFAULT '',
    email VARCHAR(160) NOT NULL DEFAULT '',
    title VARCHAR(255) NOT NULL,
    body LONGTEXT NOT NULL,
    status VARCHAR(20) NOT NULL DEFAULT 'pending',
    ip VARCHAR(64) NOT NULL DEFAULT '',
    created_at DATETIME NOT NULL,
    updated_at DATETIME NOT NULL,
    UNIQUE KEY qa_questions_imported (imported_id),
    INDEX qa_questions_status (status),
    INDEX qa_questions_created (created_at)
  ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci");

  $pdo->exec("CREATE TABLE IF NOT EXISTS qa_answers (
    id INT AUTO_INCREMENT PRIMARY KEY,
    question_id INT NOT NULL,
    imported_id INT NULL,
    body LONGTEXT NOT NULL,
    answerer_name VARCHAR(160) NOT NULL DEFAULT '',
    created_at DATETIME NOT NULL,
    updated_at DATETIME NOT NULL,
    UNIQUE KEY qa_answers_imported (imported_id),
    INDEX qa_answers_question (question_id),
    CONSTRAINT qa_answers_question_fk FOREIGN KEY (question_id) REFERENCES qa_questions(id) ON DELETE CASCADE
  ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci");

  safa_qa_seed_imported($pdo);
}

function safa_qa_seed_imported(PDO $pdo)
{
  $path = safa_qa_seed_path();
  if ($path === '') {
    return;
  }
  $raw = json_decode((string) file_get_contents($path), true);
  $items = is_array($raw) ? ($raw['questions'] ?? []) : [];
  if (!is_array($items) || !$items) {
    return;
  }

  $findQ = $pdo->prepare('SELECT id FROM qa_questions WHERE imported_id = ?');
  $insertQ = $pdo->prepare('INSERT INTO qa_questions (imported_id, name, phone, email, title, body, status, ip, created_at, updated_at) VALUES (?,?,?,?,?,?,?,?,?,?)');
  $findA = $pdo->prepare('SELECT id FROM qa_answers WHERE imported_id = ? OR question_id = ?');
  $insertA = $pdo->prepare('INSERT INTO qa_answers (question_id, imported_id, body, answerer_name, created_at, updated_at) VALUES (?,?,?,?,?,?)');

  foreach ($items as $item) {
    $importedId = (int) ($item['imported_id'] ?? 0);
    if ($importedId <= 0) {
      continue;
    }
    $findQ->execute([$importedId]);
    $row = $findQ->fetch(PDO::FETCH_ASSOC);
    $created = safa_qa_datetime($item['created_at'] ?? '');
    if ($row) {
      $qid = (int) $row['id'];
    } else {
      $insertQ->execute([
        $importedId,
        safa_qa_clip($item['name'] ?? 'প্রশাসন', 160) ?: 'প্রশাসন',
        safa_qa_clip($item['phone'] ?? '', 80),
        safa_qa_clip($item['email'] ?? '', 160),
        safa_qa_clip($item['title'] ?? '', 255),
        (string) ($item['body'] ?? ''),
        safa_qa_status($item['status'] ?? 'published'),
        '',
        $created,
        $created,
      ]);
      $qid = (int) $pdo->lastInsertId();
    }

    $answer = $item['answer'] ?? null;
    if (!is_array($answer) || $qid <= 0) {
      continue;
    }
    $ansImported = (int) ($answer['imported_id'] ?? 0);
    $findA->execute([$ansImported ?: 0, $qid]);
    if ($findA->fetch(PDO::FETCH_ASSOC)) {
      continue;
    }
    $ansCreated = safa_qa_datetime($answer['created_at'] ?? $created);
    $insertA->execute([
      $qid,
      $ansImported ?: null,
      (string) ($answer['body'] ?? ''),
      safa_qa_clip($answer['answerer_name'] ?? 'প্রশাসন', 160) ?: 'প্রশাসন',
      $ansCreated,
      $ansCreated,
    ]);
  }
}

function safa_qa_datetime($value)
{
  $value = trim((string) $value);
  if (preg_match('/^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}$/', $value)) {
    return $value;
  }
  $ts = strtotime($value);
  if ($ts) {
    return date('Y-m-d H:i:s', $ts);
  }
  return date('Y-m-d H:i:s');
}

function safa_qa_clip($value, $max)
{
  $value = trim((string) $value);
  if (function_exists('mb_substr')) {
    return mb_substr($value, 0, $max);
  }
  return substr($value, 0, $max);
}

function safa_qa_status($value)
{
  $value = strtolower(trim((string) $value));
  return in_array($value, ['pending', 'answered', 'published'], true) ? $value : 'pending';
}

function safa_qa_public_row(array $row)
{
  return [
    'id' => (int) $row['id'],
    'name' => $row['name'],
    'title' => $row['title'],
    'body' => $row['body'],
    'created_at' => $row['created_at'],
    'answer' => !empty($row['answer_body']) ? [
      'body' => $row['answer_body'],
      'answerer_name' => $row['answerer_name'] ?: 'প্রশাসন',
      'created_at' => $row['answered_at'],
    ] : null,
  ];
}

function safa_qa_admin_row(array $row)
{
  $hasAnswer = !empty($row['answer_id']);
  return [
    'id' => (int) $row['id'],
    'name' => $row['name'],
    'phone' => $row['phone'],
    'email' => $row['email'],
    'title' => $row['title'],
    'body' => $row['body'],
    'status' => $row['status'],
    'created_at' => $row['created_at'],
    'updated_at' => $row['updated_at'],
    'has_answer' => $hasAnswer,
    'answer' => $hasAnswer ? [
      'id' => (int) $row['answer_id'],
      'body' => $row['answer_body'],
      'answerer_name' => $row['answerer_name'] ?: '',
      'created_at' => $row['answered_at'],
      'updated_at' => $row['answer_updated_at'],
    ] : null,
  ];
}

function safa_qa_select_sql()
{
  return 'SELECT q.id, q.imported_id, q.name, q.phone, q.email, q.title, q.body, q.status, q.created_at, q.updated_at,
    a.id AS answer_id, a.body AS answer_body, a.answerer_name, a.created_at AS answered_at, a.updated_at AS answer_updated_at
    FROM qa_questions q
    LEFT JOIN qa_answers a ON a.question_id = q.id';
}

function safa_qa_pending_count(PDO $pdo)
{
  return (int) $pdo->query("SELECT COUNT(*) FROM qa_questions WHERE status = 'pending'")->fetchColumn();
}
function safa_qa_handle(PDO $pdo, array $parts, $method)
{
  if (($parts[0] ?? '') !== 'qa') {
    return false;
  }

  if (($parts[1] ?? '') === 'manage') {
    require_perm($pdo, 'qa');
    if ($method === 'GET' && !isset($parts[2])) {
      safa_qa_admin_list($pdo);
    }
    if ($method === 'POST' && isset($parts[2])) {
      safa_qa_admin_save($pdo, (int) $parts[2]);
    }
    if ($method === 'DELETE' && isset($parts[2])) {
      $id = (int) $parts[2];
      $stmt = $pdo->prepare('DELETE FROM qa_questions WHERE id = ?');
      $stmt->execute([$id]);
      send(['ok' => true, 'pendingCount' => safa_qa_pending_count($pdo)]);
    }
    send(['error' => 'Not found'], 404);
  }

  if (isset($parts[1])) {
    send(['error' => 'Not found'], 404);
  }

  if ($method === 'GET') {
    safa_qa_public_list($pdo);
  }
  if ($method === 'POST') {
    safa_qa_submit($pdo);
  }
  send(['error' => 'Method not allowed'], 405);
}

function safa_qa_public_list(PDO $pdo)
{
  $q = trim((string) ($_GET['q'] ?? ''));
  $page = max(1, (int) ($_GET['page'] ?? 1));
  $per = (int) ($_GET['per'] ?? 8);
  if ($per < 1) $per = 8;
  if ($per > 30) $per = 30;
  $offset = ($page - 1) * $per;

  $where = "q.status = 'published' AND a.id IS NOT NULL AND a.body <> ''";
  $params = [];
  if ($q !== '') {
    $where .= ' AND (q.title LIKE ? OR q.body LIKE ? OR q.name LIKE ? OR a.body LIKE ?)';
    $like = '%' . $q . '%';
    $params = [$like, $like, $like, $like];
  }

  $count = $pdo->prepare('SELECT COUNT(*) FROM qa_questions q INNER JOIN qa_answers a ON a.question_id = q.id WHERE ' . $where);
  $count->execute($params);
  $total = (int) $count->fetchColumn();

  $sql = safa_qa_select_sql() . " WHERE $where ORDER BY q.created_at DESC, q.id DESC LIMIT $per OFFSET $offset";
  $stmt = $pdo->prepare($sql);
  $stmt->execute($params);
  $rows = array_map('safa_qa_public_row', $stmt->fetchAll(PDO::FETCH_ASSOC));
  send([
    'questions' => $rows,
    'total' => $total,
    'page' => $page,
    'per' => $per,
    'pages' => $total ? (int) ceil($total / $per) : 1,
  ]);
}

function safa_qa_submit(PDO $pdo)
{
  iisac_rate_limit('qa-submit', 5, 3600);
  $body = json_body();

  $honeypot = trim((string) ($body['website'] ?? $body['company'] ?? $body['hp'] ?? ''));
  if ($honeypot !== '') {
    send(['ok' => true, 'queued' => true]);
  }

  $name = safa_qa_clip($body['name'] ?? '', 160);
  $title = safa_qa_clip($body['title'] ?? '', 255);
  $details = trim((string) ($body['body'] ?? $body['question'] ?? $body['details'] ?? ''));
  $phone = safa_qa_clip($body['phone'] ?? $body['mobile'] ?? '', 80);
  $email = safa_qa_clip($body['email'] ?? '', 160);

  $nameLen = function_exists('mb_strlen') ? mb_strlen($name) : strlen($name);
  $titleLen = function_exists('mb_strlen') ? mb_strlen($title) : strlen($title);
  $detailsLen = function_exists('mb_strlen') ? mb_strlen($details) : strlen($details);

  if ($name === '' || $nameLen < 2) {
    send(['error' => 'Name is required.', 'messageBn' => 'নাম লিখুন।', 'messageEn' => 'Name is required.'], 400);
  }
  if ($title === '' || $titleLen < 4) {
    send(['error' => 'Question title is required.', 'messageBn' => 'প্রশ্নের শিরোনাম লিখুন।', 'messageEn' => 'Question title is required.'], 400);
  }
  if ($details === '' || $detailsLen < 8) {
    send(['error' => 'Question details are required.', 'messageBn' => 'প্রশ্নের বিবরণ লিখুন।', 'messageEn' => 'Question details are required.'], 400);
  }
  if ($detailsLen > 4000) {
    send(['error' => 'Question is too long.', 'messageBn' => 'প্রশ্নটি অনেক বড়। একটু সংক্ষেপ করুন।', 'messageEn' => 'Question is too long.'], 400);
  }
  if ($email !== '' && !filter_var($email, FILTER_VALIDATE_EMAIL)) {
    send(['error' => 'Enter a valid email or leave it blank.', 'messageBn' => 'সঠিক ইমেইল দিন, অথবা খালি রাখুন।', 'messageEn' => 'Enter a valid email or leave it blank.'], 400);
  }
  if ($phone !== '' && !preg_match('/^[0-9+\-\s]{6,20}$/', $phone)) {
    send(['error' => 'Enter a valid mobile number or leave it blank.', 'messageBn' => 'সঠিক মোবাইল নম্বর দিন, অথবা খালি রাখুন।', 'messageEn' => 'Enter a valid mobile number or leave it blank.'], 400);
  }

  $now = date('Y-m-d H:i:s');
  $ip = function_exists('iisac_client_ip') ? iisac_client_ip() : (string) ($_SERVER['REMOTE_ADDR'] ?? '');
  $stmt = $pdo->prepare('INSERT INTO qa_questions (imported_id, name, phone, email, title, body, status, ip, created_at, updated_at) VALUES (NULL,?,?,?,?,?,?,?,?,?)');
  $stmt->execute([$name, $phone, $email, $title, $details, 'pending', safa_qa_clip($ip, 64), $now, $now]);
  send([
    'ok' => true,
    'messageBn' => 'আপনার প্রশ্ন জমা হয়েছে। উত্তর দেওয়া বা অনুমোদনের পরে এটি প্রকাশিত হবে।',
    'messageEn' => 'Your question has been received. It will be published after it is answered or approved.',
  ]);
}

function safa_qa_admin_list(PDO $pdo)
{
  $status = strtolower(trim((string) ($_GET['status'] ?? 'all')));
  $q = trim((string) ($_GET['q'] ?? ''));
  $where = '1=1';
  $params = [];
  if ($status === 'pending') {
    $where .= " AND q.status = 'pending'";
  } elseif ($status === 'answered') {
    $where .= " AND q.status = 'answered'";
  } elseif ($status === 'published') {
    $where .= " AND q.status = 'published'";
  }
  if ($q !== '') {
    $where .= ' AND (q.title LIKE ? OR q.body LIKE ? OR q.name LIKE ? OR q.phone LIKE ? OR q.email LIKE ? OR a.body LIKE ?)';
    $like = '%' . $q . '%';
    $params = [$like, $like, $like, $like, $like, $like];
  }
  $sql = safa_qa_select_sql() . " WHERE $where ORDER BY (q.status = 'pending') DESC, q.created_at DESC, q.id DESC";
  $stmt = $pdo->prepare($sql);
  $stmt->execute($params);
  $rows = array_map('safa_qa_admin_row', $stmt->fetchAll(PDO::FETCH_ASSOC));
  send([
    'questions' => $rows,
    'pendingCount' => safa_qa_pending_count($pdo),
  ]);
}

function safa_qa_admin_save(PDO $pdo, $id)
{
  if ($id <= 0) {
    send(['error' => 'Question not found.'], 404);
  }
  $stmt = $pdo->prepare(safa_qa_select_sql() . ' WHERE q.id = ?');
  $stmt->execute([$id]);
  $row = $stmt->fetch(PDO::FETCH_ASSOC);
  if (!$row) {
    send(['error' => 'Question not found.'], 404);
  }

  $body = json_body();
  $now = date('Y-m-d H:i:s');
  $account = account_of($pdo, require_user($pdo));
  $defaultAnswerer = trim((string) (($account['display_name'] ?? '') ?: ($account['username'] ?? '') ?: 'প্রশাসন'));

  $newStatus = array_key_exists('status', $body) ? safa_qa_status($body['status']) : $row['status'];
  $answerText = null;
  if (array_key_exists('answer', $body)) {
    $answerText = trim((string) $body['answer']);
  } elseif (array_key_exists('answer_body', $body)) {
    $answerText = trim((string) $body['answer_body']);
  }
  $answerer = array_key_exists('answerer_name', $body) ? safa_qa_clip($body['answerer_name'], 160) : null;

  if ($answerText !== null) {
    if ($answerText === '') {
      $pdo->prepare('DELETE FROM qa_answers WHERE question_id = ?')->execute([$id]);
      if ($newStatus !== 'pending' && empty($body['status'])) {
        $newStatus = 'pending';
      }
    } else {
      $answererName = $answerer !== null && $answerer !== '' ? $answerer : ($row['answerer_name'] ?: $defaultAnswerer);
      if (!empty($row['answer_id'])) {
        $pdo->prepare('UPDATE qa_answers SET body = ?, answerer_name = ?, updated_at = ? WHERE question_id = ?')
          ->execute([$answerText, $answererName, $now, $id]);
      } else {
        $pdo->prepare('INSERT INTO qa_answers (question_id, imported_id, body, answerer_name, created_at, updated_at) VALUES (?,NULL,?,?,?,?)')
          ->execute([$id, $answerText, $answererName, $now, $now]);
      }
      if ($newStatus === 'pending' && empty($body['status'])) {
        $newStatus = 'answered';
      }
    }
  }

  if ($newStatus === 'published') {
    $has = $pdo->prepare("SELECT id FROM qa_answers WHERE question_id = ? AND body <> ''");
    $has->execute([$id]);
    if (!$has->fetch(PDO::FETCH_ASSOC)) {
      send(['error' => 'Write an answer before publishing.', 'messageBn' => 'প্রকাশ করার আগে উত্তর লিখুন।', 'messageEn' => 'Write an answer before publishing.'], 400);
    }
  }

  $pdo->prepare('UPDATE qa_questions SET status = ?, updated_at = ? WHERE id = ?')->execute([$newStatus, $now, $id]);
  $stmt->execute([$id]);
  $fresh = $stmt->fetch(PDO::FETCH_ASSOC);
  send(['ok' => true, 'question' => safa_qa_admin_row($fresh), 'pendingCount' => safa_qa_pending_count($pdo)]);
}
