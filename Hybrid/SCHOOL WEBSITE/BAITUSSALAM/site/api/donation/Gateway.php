<?php
/**
 * Gateway-ready donation payment interface.
 * ManualBankingGateway is the only shipped provider; online gateways can implement this later.
 */
interface DonationGatewayInterface {
  /** @return string provider key */
  public function key(): string;
  /** Whether this gateway can charge online now */
  public function supportsOnlineCharge(): bool;
  /**
   * Start an online charge when supported. Manual gateway returns pending/manual instructions.
   * @param array $payload amount, categoryId, contact, donorName, note, accountId
   * @return array{status:string,reference:string,message:string,redirectUrl?:string}
   */
  public function initiate(array $payload): array;
}

final class ManualBankingGateway implements DonationGatewayInterface {
  public function key(): string { return 'manual'; }
  public function supportsOnlineCharge(): bool { return false; }
  public function initiate(array $payload): array {
    $ref = 'MAN-' . strtoupper(bin2hex(random_bytes(4)));
    return [
      'status' => 'pending_manual',
      'reference' => $ref,
      'message' => 'Transfer manually using the published accounts, then keep your reference.',
    ];
  }
}

function donation_gateway(?string $preferred = null): DonationGatewayInterface {
  // Future: map bkash/sslcommerz keys here without changing callers.
  return new ManualBankingGateway();
}
