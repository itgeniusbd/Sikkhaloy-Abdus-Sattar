<?php
require_once __DIR__ . '/donation/Gateway.php';

function donations_ensure(PDO $pdo): void {
  $pdo->exec('CREATE TABLE IF NOT EXISTS donation_categories (
    id INT AUTO_INCREMENT PRIMARY KEY,
    name_bn VARCHAR(200) NOT NULL DEFAULT \'\',
    name_en VARCHAR(200) NOT NULL DEFAULT \'\',
    description_bn TEXT,
    description_en TEXT,
    sort_order INT NOT NULL DEFAULT 0,
    active TINYINT NOT NULL DEFAULT 1,
    created_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP
  ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci');

  $pdo->exec('CREATE TABLE IF NOT EXISTS donation_accounts (
    id INT AUTO_INCREMENT PRIMARY KEY,
    account_type VARCHAR(20) NOT NULL DEFAULT \'mobile\',
    label_bn VARCHAR(160) NOT NULL DEFAULT \'\',
    label_en VARCHAR(160) NOT NULL DEFAULT \'\',
    provider VARCHAR(80) NOT NULL DEFAULT \'\',
    account_name VARCHAR(160) NOT NULL DEFAULT \'\',
    account_number VARCHAR(80) NOT NULL DEFAULT \'\',
    bank_name VARCHAR(160) NOT NULL DEFAULT \'\',
    branch_name VARCHAR(160) NOT NULL DEFAULT \'\',
    routing_number VARCHAR(40) NOT NULL DEFAULT \'\',
    instructions_bn TEXT,
    instructions_en TEXT,
    sort_order INT NOT NULL DEFAULT 0,
    active TINYINT NOT NULL DEFAULT 1,
    created_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP
  ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci');

  $pdo->exec('CREATE TABLE IF NOT EXISTS donation_submissions (
    id INT AUTO_INCREMENT PRIMARY KEY,
    category_id INT NULL,
    account_id INT NULL,
    amount DECIMAL(14,2) NOT NULL,
    donor_name VARCHAR(160) NOT NULL DEFAULT \'\',
    contact VARCHAR(160) NOT NULL,
    note TEXT,
    payment_method VARCHAR(40) NOT NULL DEFAULT \'manual\',
    payment_ref VARCHAR(80) NOT NULL DEFAULT \'\',
    gateway_key VARCHAR(40) NOT NULL DEFAULT \'manual\',
    status VARCHAR(30) NOT NULL DEFAULT \'pending\',
    created_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
    INDEX (category_id),
    INDEX (status),
    INDEX (created_at)
  ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci');
  donations_ensure_column($pdo, 'donation_submissions', 'transaction_id', "VARCHAR(80) NOT NULL DEFAULT ''");
  donations_ensure_column($pdo, 'donation_submissions', 'sender_number', "VARCHAR(40) NOT NULL DEFAULT ''");
  // Duplicate tx per method: soft unique via lookup (empty tx excluded)
  try {
    $pdo->exec('CREATE INDEX idx_donation_tx_method ON donation_submissions (payment_method, transaction_id)');
  } catch (Throwable $e) {
    /* index may already exist */
  }
}

function donations_ensure_column(PDO $pdo, string $table, string $column, string $definition): void {
  $stmt = $pdo->prepare('SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = ? AND COLUMN_NAME = ?');
  $stmt->execute([$table, $column]);
  if ((int) $stmt->fetchColumn() === 0) {
    $pdo->exec("ALTER TABLE `{$table}` ADD COLUMN `{$column}` {$definition}");
  }
}

function donations_clean_text($v, int $max): string {
  if (!is_string($v)) throw new InvalidArgumentException('Invalid text field');
  if (mb_strlen($v, 'UTF-8') > $max) throw new InvalidArgumentException('Text too long');
  if (preg_match('/[\x00-\x08\x0B\x0C\x0E-\x1F]/', $v)) throw new InvalidArgumentException('Invalid characters');
  return trim($v);
}

function donations_map_category(array $row): array {
  return [
    'id' => (int) $row['id'],
    'nameBn' => $row['name_bn'] ?? '',
    'nameEn' => $row['name_en'] ?? '',
    'descriptionBn' => $row['description_bn'] ?? '',
    'descriptionEn' => $row['description_en'] ?? '',
    'sortOrder' => (int) ($row['sort_order'] ?? 0),
    'active' => ((int) ($row['active'] ?? 1)) !== 0,
    'createdAt' => $row['created_at'] ?? '',
  ];
}

function donations_map_account(array $row, bool $public = false): array {
  $out = [
    'id' => (int) $row['id'],
    'accountType' => $row['account_type'] ?? 'mobile',
    'labelBn' => $row['label_bn'] ?? '',
    'labelEn' => $row['label_en'] ?? '',
    'provider' => $row['provider'] ?? '',
    'accountName' => $row['account_name'] ?? '',
    'accountNumber' => $row['account_number'] ?? '',
    'bankName' => $row['bank_name'] ?? '',
    'branchName' => $row['branch_name'] ?? '',
    'routingNumber' => $row['routing_number'] ?? '',
    'instructionsBn' => $row['instructions_bn'] ?? '',
    'instructionsEn' => $row['instructions_en'] ?? '',
    'sortOrder' => (int) ($row['sort_order'] ?? 0),
    'active' => ((int) ($row['active'] ?? 1)) !== 0,
    'createdAt' => $row['created_at'] ?? '',
  ];
  if ($public) {
    unset($out['createdAt']);
  }
  return $out;
}

function donations_map_submission(array $row): array {
  return [
    'id' => (int) $row['id'],
    'categoryId' => $row['category_id'] !== null ? (int) $row['category_id'] : null,
    'accountId' => $row['account_id'] !== null ? (int) $row['account_id'] : null,
    'categoryNameBn' => $row['category_name_bn'] ?? '',
    'categoryNameEn' => $row['category_name_en'] ?? '',
    'amount' => (float) $row['amount'],
    'donorName' => $row['donor_name'] ?? '',
    'contact' => $row['contact'] ?? '',
    'note' => $row['note'] ?? '',
    'paymentMethod' => $row['payment_method'] ?? 'manual',
    'paymentRef' => $row['payment_ref'] ?? '',
    'transactionId' => $row['transaction_id'] ?? '',
    'senderNumber' => $row['sender_number'] ?? '',
    'gatewayKey' => $row['gateway_key'] ?? 'manual',
    'status' => $row['status'] ?? 'pending',
    'createdAt' => $row['created_at'] ?? '',
  ];
}

function donations_public_payload(PDO $pdo): array {
  donations_ensure($pdo);
  $cats = $pdo->query('SELECT * FROM donation_categories WHERE active = 1 ORDER BY sort_order ASC, id ASC')->fetchAll(PDO::FETCH_ASSOC);
  $accs = $pdo->query('SELECT * FROM donation_accounts WHERE active = 1 ORDER BY sort_order ASC, id ASC')->fetchAll(PDO::FETCH_ASSOC);
  $gateway = donation_gateway();
  return [
    'categories' => array_map('donations_map_category', $cats),
    'accounts' => array_map(fn($r) => donations_map_account($r, true), $accs),
    'gateway' => [
      'key' => $gateway->key(),
      'supportsOnlineCharge' => $gateway->supportsOnlineCharge(),
      'mode' => 'manual',
    ],
  ];
}

function donations_handle(array $parts, string $method, PDO $pdo, array $config): bool {
  if (($parts[0] ?? '') !== 'donations') return false;
  donations_ensure($pdo);
  $action = $parts[1] ?? '';

  if ($action === '' && $method === 'GET') {
    send(donations_public_payload($pdo));
  }

  if ($action === 'submit' && $method === 'POST') {
    if (function_exists('iisac_rate_limit')) iisac_rate_limit('donation-submit', 20, 60);
    $body = json_body();
    try {
      $contact = donations_clean_text($body['contact'] ?? '', 160);
      $donor = donations_clean_text($body['donorName'] ?? ($body['donor_name'] ?? ''), 160);
      $note = donations_clean_text($body['note'] ?? '', 2000);
      $sender = donations_clean_text($body['senderNumber'] ?? ($body['sender_number'] ?? ''), 40);
      $methodRaw = donations_clean_text($body['paymentMethod'] ?? ($body['payment_method'] ?? ''), 40);
      $txRaw = $body['transactionId'] ?? ($body['transaction_id'] ?? ($body['paymentRef'] ?? ''));
      if (!is_string($txRaw)) throw new InvalidArgumentException('tx_required');
      $tx = trim($txRaw);
      if ($tx === '') throw new InvalidArgumentException('tx_required');
      if (mb_strlen($tx, 'UTF-8') > 80) throw new InvalidArgumentException('tx_invalid');
      if (!preg_match('/^[A-Za-z0-9][A-Za-z0-9\\-_\\/. ]{2,79}$/u', $tx)) throw new InvalidArgumentException('tx_invalid');
      $amountRaw = $body['amount'] ?? null;
      if (!is_numeric($amountRaw)) throw new InvalidArgumentException('amount_required');
      $amount = round((float) $amountRaw, 2);
      if ($amount < 1 || $amount > 100000000) throw new InvalidArgumentException('amount_range');
      if ($contact === '') throw new InvalidArgumentException('contact_required');
      $allowedMethods = ['bkash', 'nagad', 'rocket', 'bank', 'other'];
      $paymentMethod = strtolower($methodRaw);
      if ($paymentMethod === '' || $paymentMethod === 'manual') $paymentMethod = 'other';
      if (!in_array($paymentMethod, $allowedMethods, true)) throw new InvalidArgumentException('method_required');
      if ($sender === '') throw new InvalidArgumentException('sender_required');
      $categoryId = isset($body['categoryId']) ? (int) $body['categoryId'] : 0;
      $accountId = isset($body['accountId']) ? (int) $body['accountId'] : 0;
      $categoryNameBn = '';
      $categoryNameEn = '';
      if ($categoryId > 0) {
        $c = $pdo->prepare('SELECT id, name_bn, name_en FROM donation_categories WHERE id = ? AND active = 1');
        $c->execute([$categoryId]);
        $crow = $c->fetch(PDO::FETCH_ASSOC);
        if (!$crow) throw new InvalidArgumentException('fund_unavailable');
        $categoryNameBn = (string) ($crow['name_bn'] ?? '');
        $categoryNameEn = (string) ($crow['name_en'] ?? '');
      } else {
        $categoryId = null;
      }
      if ($accountId > 0) {
        $a = $pdo->prepare('SELECT id FROM donation_accounts WHERE id = ? AND active = 1');
        $a->execute([$accountId]);
        if (!$a->fetchColumn()) throw new InvalidArgumentException('account_unavailable');
      } else {
        $accountId = null;
      }
      $dup = $pdo->prepare('SELECT id, payment_ref FROM donation_submissions WHERE payment_method = ? AND transaction_id = ? LIMIT 1');
      $dup->execute([$paymentMethod, $tx]);
      $existing = $dup->fetch(PDO::FETCH_ASSOC);
      if ($existing) {
        send([
          'error' => 'tx_duplicate',
          'code' => 'tx_duplicate',
          'messageBn' => 'এই ট্রানজেকশন আইডি ইতোমধ্যে জমা হয়েছে।',
          'messageEn' => 'This transaction ID was already submitted.',
          'reference' => $existing['payment_ref'] ?? '',
          'id' => (int) $existing['id'],
        ], 409);
      }
    } catch (InvalidArgumentException $e) {
      $code = $e->getMessage();
      $map = [
        'tx_required' => ['ট্রানজেকশন আইডি দিন', 'Please enter the transaction ID'],
        'tx_invalid' => ['ট্রানজেকশন আইডি সঠিক নয়', 'Transaction ID looks invalid'],
        'amount_required' => ['দানের পরিমাণ লিখুন', 'Please enter the donation amount'],
        'amount_range' => ['দানের পরিমাণ সঠিক নয়', 'Donation amount is out of range'],
        'contact_required' => ['ফোন বা ইমেইল দিন', 'Please enter a phone or email'],
        'method_required' => ['পেমেন্ট পদ্ধতি বেছে নিন', 'Please choose a payment method'],
        'sender_required' => ['প্রেরকের নম্বর দিন', 'Please enter the sender number'],
        'fund_unavailable' => ['নির্বাচিত তহবিল পাওয়া যায়নি', 'Selected fund is unavailable'],
        'account_unavailable' => ['নির্বাচিত অ্যাকাউন্ট পাওয়া যায়নি', 'Selected account is unavailable'],
      ];
      $pair = $map[$code] ?? ['জমা দেওয়া যায়নি। আবার চেষ্টা করুন।', 'Could not submit. Please try again.'];
      send(['error' => $pair[1], 'code' => $code, 'messageBn' => $pair[0], 'messageEn' => $pair[1]], 400);
    }

    $gateway = donation_gateway($body['gateway'] ?? null);
    $init = $gateway->initiate([
      'amount' => $amount,
      'categoryId' => $categoryId,
      'accountId' => $accountId,
      'contact' => $contact,
      'donorName' => $donor,
      'note' => $note,
      'transactionId' => $tx,
      'paymentMethod' => $paymentMethod,
    ]);
    $stmt = $pdo->prepare('INSERT INTO donation_submissions
      (category_id, account_id, amount, donor_name, contact, note, payment_method, payment_ref, gateway_key, status, transaction_id, sender_number)
      VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)');
    $stmt->execute([
      $categoryId,
      $accountId,
      $amount,
      $donor,
      $contact,
      $note,
      $paymentMethod,
      (string) ($init['reference'] ?? ''),
      $gateway->key(),
      (string) ($init['status'] ?? 'pending_manual'),
      $tx,
      $sender,
    ]);
    send([
      'ok' => true,
      'id' => (int) $pdo->lastInsertId(),
      'reference' => $init['reference'] ?? '',
      'status' => $init['status'] ?? 'pending_manual',
      'transactionId' => $tx,
      'paymentMethod' => $paymentMethod,
      'amount' => $amount,
      'categoryId' => $categoryId,
      'categoryNameBn' => $categoryNameBn,
      'categoryNameEn' => $categoryNameEn,
      'gateway' => $gateway->key(),
      'supportsOnlineCharge' => $gateway->supportsOnlineCharge(),
    ], 201);
  }

  // ---- Admin: categories ----
  if ($action === 'categories' && $method === 'GET') {
    require_perm($pdo, 'donations');
    $rows = $pdo->query('SELECT * FROM donation_categories ORDER BY sort_order ASC, id ASC')->fetchAll(PDO::FETCH_ASSOC);
    send(['categories' => array_map('donations_map_category', $rows)]);
  }

  if ($action === 'categories' && $method === 'POST') {
    require_perm($pdo, 'donations');
    $body = json_body();
    try {
      $id = (int) ($body['id'] ?? 0);
      $nameBn = donations_clean_text($body['nameBn'] ?? '', 200);
      $nameEn = donations_clean_text($body['nameEn'] ?? '', 200);
      $descBn = donations_clean_text($body['descriptionBn'] ?? '', 4000);
      $descEn = donations_clean_text($body['descriptionEn'] ?? '', 4000);
      $sort = (int) ($body['sortOrder'] ?? 0);
      $active = !empty($body['active']) ? 1 : 0;
      if ($nameBn === '' && $nameEn === '') throw new InvalidArgumentException('Category name required');
    } catch (InvalidArgumentException $e) {
      send(['error' => $e->getMessage()], 400);
    }
    if ($id > 0) {
      $pdo->prepare('UPDATE donation_categories SET name_bn=?, name_en=?, description_bn=?, description_en=?, sort_order=?, active=? WHERE id=?')
        ->execute([$nameBn, $nameEn, $descBn, $descEn, $sort, $active, $id]);
    } else {
      $pdo->prepare('INSERT INTO donation_categories (name_bn, name_en, description_bn, description_en, sort_order, active) VALUES (?,?,?,?,?,?)')
        ->execute([$nameBn, $nameEn, $descBn, $descEn, $sort, $active]);
      $id = (int) $pdo->lastInsertId();
    }
    $row = $pdo->prepare('SELECT * FROM donation_categories WHERE id=?');
    $row->execute([$id]);
    send(['category' => donations_map_category($row->fetch(PDO::FETCH_ASSOC))]);
  }

  if ($action === 'categories' && isset($parts[2]) && $method === 'DELETE') {
    require_perm($pdo, 'donations');
    $id = (int) $parts[2];
    $pdo->prepare('DELETE FROM donation_categories WHERE id=?')->execute([$id]);
    send(['ok' => true]);
  }

  // ---- Admin: accounts ----
  if ($action === 'accounts' && $method === 'GET') {
    require_perm($pdo, 'donations');
    $rows = $pdo->query('SELECT * FROM donation_accounts ORDER BY sort_order ASC, id ASC')->fetchAll(PDO::FETCH_ASSOC);
    send(['accounts' => array_map(fn($r) => donations_map_account($r, false), $rows)]);
  }

  if ($action === 'accounts' && $method === 'POST') {
    require_perm($pdo, 'donations');
    $body = json_body();
    try {
      $id = (int) ($body['id'] ?? 0);
      $type = strtolower(donations_clean_text($body['accountType'] ?? 'mobile', 20));
      if (!in_array($type, ['mobile', 'bank'], true)) throw new InvalidArgumentException('accountType must be mobile or bank');
      $labelBn = donations_clean_text($body['labelBn'] ?? '', 160);
      $labelEn = donations_clean_text($body['labelEn'] ?? '', 160);
      $provider = donations_clean_text($body['provider'] ?? '', 80);
      $accountName = donations_clean_text($body['accountName'] ?? '', 160);
      $accountNumber = donations_clean_text($body['accountNumber'] ?? '', 80);
      $bankName = donations_clean_text($body['bankName'] ?? '', 160);
      $branchName = donations_clean_text($body['branchName'] ?? '', 160);
      $routing = donations_clean_text($body['routingNumber'] ?? '', 40);
      $instBn = donations_clean_text($body['instructionsBn'] ?? '', 4000);
      $instEn = donations_clean_text($body['instructionsEn'] ?? '', 4000);
      $sort = (int) ($body['sortOrder'] ?? 0);
      $active = !empty($body['active']) ? 1 : 0;
      // Allow empty account numbers so admin can create placeholder rows intentionally.
    } catch (InvalidArgumentException $e) {
      send(['error' => $e->getMessage()], 400);
    }
    if ($id > 0) {
      $pdo->prepare('UPDATE donation_accounts SET account_type=?, label_bn=?, label_en=?, provider=?, account_name=?, account_number=?, bank_name=?, branch_name=?, routing_number=?, instructions_bn=?, instructions_en=?, sort_order=?, active=? WHERE id=?')
        ->execute([$type, $labelBn, $labelEn, $provider, $accountName, $accountNumber, $bankName, $branchName, $routing, $instBn, $instEn, $sort, $active, $id]);
    } else {
      $pdo->prepare('INSERT INTO donation_accounts (account_type, label_bn, label_en, provider, account_name, account_number, bank_name, branch_name, routing_number, instructions_bn, instructions_en, sort_order, active) VALUES (?,?,?,?,?,?,?,?,?,?,?,?,?)')
        ->execute([$type, $labelBn, $labelEn, $provider, $accountName, $accountNumber, $bankName, $branchName, $routing, $instBn, $instEn, $sort, $active]);
      $id = (int) $pdo->lastInsertId();
    }
    $row = $pdo->prepare('SELECT * FROM donation_accounts WHERE id=?');
    $row->execute([$id]);
    send(['account' => donations_map_account($row->fetch(PDO::FETCH_ASSOC))]);
  }

  if ($action === 'accounts' && isset($parts[2]) && $method === 'DELETE') {
    require_perm($pdo, 'donations');
    $id = (int) $parts[2];
    $pdo->prepare('DELETE FROM donation_accounts WHERE id=?')->execute([$id]);
    send(['ok' => true]);
  }

  // ---- Admin: submissions ----
  if ($action === 'submissions' && $method === 'GET') {
    require_perm($pdo, 'donations');
    $sql = 'SELECT s.*, c.name_bn AS category_name_bn, c.name_en AS category_name_en
      FROM donation_submissions s
      LEFT JOIN donation_categories c ON c.id = s.category_id
      ORDER BY s.id DESC LIMIT 500';
    $rows = $pdo->query($sql)->fetchAll(PDO::FETCH_ASSOC);
    send(['submissions' => array_map('donations_map_submission', $rows)]);
  }

  if ($action === 'submissions' && isset($parts[2]) && ($parts[3] ?? '') === 'status' && $method === 'POST') {
    require_perm($pdo, 'donations');
    $id = (int) $parts[2];
    $body = json_body();
    $status = strtolower(trim((string) ($body['status'] ?? '')));
    $allowed = ['pending', 'pending_manual', 'confirmed', 'rejected', 'cancelled'];
    if (!in_array($status, $allowed, true)) send(['error' => 'Invalid status'], 400);
    $pdo->prepare('UPDATE donation_submissions SET status=? WHERE id=?')->execute([$status, $id]);
    send(['ok' => true, 'id' => $id, 'status' => $status]);
  }

  if ($action === 'submissions' && isset($parts[2]) && $method === 'DELETE') {
    require_perm($pdo, 'donations');
    $id = (int) $parts[2];
    $pdo->prepare('DELETE FROM donation_submissions WHERE id=?')->execute([$id]);
    send(['ok' => true]);
  }

  send(['error' => 'Donation route not found'], 404);
  return true;
}
