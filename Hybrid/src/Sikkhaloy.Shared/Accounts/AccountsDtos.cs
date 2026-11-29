namespace Sikkhaloy.Shared.Accounts;

public sealed class AccountsIdRequest
{
    public int Id { get; set; }
}

public sealed class AccountsResult
{
    public bool Succeeded { get; set; }
    public string? Error { get; set; }
    public int Id { get; set; }
    public int Count { get; set; }
    public int Saved { get; set; }
    public int Failed { get; set; }
    public string? ReceiptNo { get; set; }
    public bool Queued { get; set; }
    public List<int> DeletedIds { get; set; } = [];
    /// <summary>Machine-readable reason when <see cref="Succeeded"/> is false (e.g. alreadyPaid, overDue, invalid).</summary>
    public string? Code { get; set; }
    /// <summary>Human-readable detail of a rejection (which pay order, due vs sent).</summary>
    public string? Detail { get; set; }
    /// <summary>True when the server rejected a queued (offline) write for good and recorded it in Hybrid_Sync_Conflict.</summary>
    public bool Conflict { get; set; }
    public int ConflictId { get; set; }
    /// <summary>True when the same offline receipt (ClientOpId) was already saved before; the existing receipt is returned.</summary>
    public bool Duplicate { get; set; }
    /// <summary>Counts of one "Send due SMS" click (SMS and push), so the page can say what was sent and why anything was skipped.</summary>
    public DueSendSummary? Summary { get; set; }
}

/// <summary>Outcome of the due-notification click: how many SMS and pushes went out and why the rest did not.</summary>
public sealed class DueSendSummary
{
    /// <summary>True when this click was the push-only button (no SMS was tried).</summary>
    public bool PushOnly { get; set; }
    public int Selected { get; set; }
    /// <summary>Students that have no current due (or are not active), so nothing was sent for them.</summary>
    public int NoDue { get; set; }
    public int NoPhone { get; set; }
    public int SmsSent { get; set; }
    public int SmsFailed { get; set; }
    public bool SmsLowBalance { get; set; }
    public int SmsBalance { get; set; }
    public int SmsNeeded { get; set; }
    /// <summary>Pushes saved for sending (the guardian also finds them in the app's notification list).</summary>
    public int PushQueued { get; set; }
    /// <summary>Of those, students whose guardian has no phone with push turned on.</summary>
    public int PushNoDevice { get; set; }
    /// <summary>Pushes skipped because the same student was just sent one.</summary>
    public int PushDuplicate { get; set; }
    /// <summary>"" = push is on; "off" = school push is off / not ready; "payment" = the payment switch is off.</summary>
    public string PushOff { get; set; } = "";
    /// <summary>text or voice.</summary>
    public string PushMode { get; set; } = "text";
}

public sealed class PaymentRoleDto
{
    public int RoleID { get; set; }
    public string Role { get; set; } = "";
    public int NumberOfPay { get; set; }
    public string? Description { get; set; }
}

public sealed class SavePaymentRoleRequest
{
    public string Role { get; set; } = "";
    public int NumberOfPay { get; set; }
    public string? Description { get; set; }
}

public sealed class AssignedRoleDto
{
    public int AssignRoleID { get; set; }
    public int RoleID { get; set; }
    public string Role { get; set; } = "";
    public int NumberOfPay { get; set; }
    public string PayFor { get; set; } = "";
    public decimal Amount { get; set; }
    public decimal LateFee { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }
    public bool Selected { get; set; }
}

public sealed class BulkAssignItem
{
    public int RoleID { get; set; }
    public string PayFor { get; set; } = "";
    public decimal Amount { get; set; }
    public decimal LateFee { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }
}

public sealed class BulkAssignRoleRequest
{
    public List<int> ClassIDs { get; set; } = [];
    public List<BulkAssignItem> Items { get; set; } = [];
}

public sealed class AssignedPayForDto
{
    public string PayFor { get; set; } = "";
    public int ClassCount { get; set; }
}

public sealed class RoleAssignStatusDto
{
    public int RoleID { get; set; }
    public string Role { get; set; } = "";
    public int NumberOfPay { get; set; }
    public string? Description { get; set; }
    public int MaxRemaining { get; set; }
    public int ClassesNeeding { get; set; }
    public int SelectedClassCount { get; set; }
    public List<AssignedPayForDto> Assigned { get; set; } = [];
}

public sealed class AssignableRolesDto
{
    public List<RoleAssignStatusDto> OneTime { get; set; } = [];
    public List<RoleAssignStatusDto> Multi { get; set; } = [];
}

public sealed class SaveAssignedRoleRequest
{
    public int ClassID { get; set; }
    public int RoleID { get; set; }
    public string PayFor { get; set; } = "";
    public decimal Amount { get; set; }
    public decimal LateFee { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }
}

public sealed class UpdateAssignedRoleRequest
{
    public int AssignRoleID { get; set; }
    public string PayFor { get; set; } = "";
    public decimal Amount { get; set; }
    public decimal LateFee { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }
}

public sealed class PayOrderStudentDto
{
    public int StudentID { get; set; }
    public int StudentClassID { get; set; }
    public int ClassID { get; set; }
    public int SubjectGroupID { get; set; }
    public int SectionID { get; set; }
    public int ShiftID { get; set; }
    public string ID { get; set; } = "";
    public string Name { get; set; } = "";
    public string? RollNo { get; set; }
    public bool IsNew { get; set; }
    public bool Selected { get; set; }
}

public sealed class CreatePayOrdersRequest
{
    public List<int> StudentClassIDs { get; set; } = [];
    public List<string> StudentIDs { get; set; } = [];
    public List<CreatePayOrderItem> Items { get; set; } = [];
}

public sealed class CreatePayOrderItem
{
    public int RoleID { get; set; }
    public int AssignRoleID { get; set; }
    public string PayFor { get; set; } = "";
    public decimal Amount { get; set; }
    public decimal LateFee { get; set; }
    public decimal Discount { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }
}

public sealed class RemovePayOrderRequest
{
    public List<int> PayOrderIDs { get; set; } = [];
}

/// <summary>One line of the remove-pay-order stream. <see cref="Finished"/> is the last line.</summary>
public sealed class RemovePayOrderProgress
{
    public int Done { get; set; }
    public int Total { get; set; }
    public int Saved { get; set; }
    public bool Finished { get; set; }
    public bool Succeeded { get; set; }
    public string? Error { get; set; }
    public int Failed { get; set; }
    public List<int> DeletedIds { get; set; } = [];
}

public sealed class ChangePayOrderDateRequest
{
    public int AssignRoleID { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }
}

public sealed class UnpaidPayOrderDto
{
    public int PayOrderID { get; set; }
    public int RoleID { get; set; }
    public int StudentID { get; set; }
    public int ClassID { get; set; }
    public int SubjectGroupID { get; set; }
    public int SectionID { get; set; }
    public int ShiftID { get; set; }
    public string ID { get; set; } = "";
    public string Name { get; set; } = "";
    public string? ClassName { get; set; }
    public string Role { get; set; } = "";
    public string PayFor { get; set; } = "";
    public decimal Amount { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }
    public bool Selected { get; set; }
}

public sealed class CashAccountDto
{
    public int AccountID { get; set; }
    public string AccountName { get; set; } = "";
    public decimal Balance { get; set; }
    public bool IsDefault { get; set; }
}

public sealed class SaveCashAccountRequest
{
    public string AccountName { get; set; } = "";
}

public sealed class AccountMoveRequest
{
    public int AccountID { get; set; }
    public decimal Amount { get; set; }
    public DateTime Date { get; set; }
    public string? Details { get; set; }
}

public sealed class AccountMoveDto
{
    public int Id { get; set; }
    public DateTime Date { get; set; }
    public decimal Amount { get; set; }
    public string? Details { get; set; }
}

public sealed class FeeStudentDto
{
    public int StudentID { get; set; }
    public int StudentClassID { get; set; }
    public int ClassID { get; set; }
    public int EducationYearID { get; set; }
    public string ID { get; set; } = "";
    public string Name { get; set; } = "";
    public string? ClassName { get; set; }
    public string? RollNo { get; set; }
    public string? Phone { get; set; }
    public string? PhotoUrl { get; set; }
    public string? FathersName { get; set; }
    public string? Section { get; set; }
    public string? Shift { get; set; }
    public string? Status { get; set; }
    public string? EducationYear { get; set; }
}

public sealed class FeeSuggestDto
{
    public string ID { get; set; } = "";
    public string Name { get; set; } = "";
    public string? ClassName { get; set; }
}

public sealed class DueRowDto
{
    public int PayOrderID { get; set; }
    public int RoleID { get; set; }
    public int EducationYearID { get; set; }
    public string Role { get; set; } = "";
    public string PayFor { get; set; } = "";
    public string? YearName { get; set; }
    public string? ClassName { get; set; }
    public decimal Amount { get; set; }
    public decimal LateFee { get; set; }
    public decimal StoredLateFee { get; set; }
    public decimal Discount { get; set; }
    public decimal LateFeeDiscount { get; set; }
    public decimal PaidAmount { get; set; }
    public decimal Due { get; set; }
    public decimal PayNow { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }
    public bool Overdue { get; set; }
    public bool CurrentYear { get; set; }
    public bool Selected { get; set; }
}

public sealed class FeeStudentBundleDto
{
    public FeeStudentDto? Student { get; set; }
    public decimal CurrentDue { get; set; }
    public List<DueRowDto> CurrentDues { get; set; } = [];
    public List<DueRowDto> OtherDues { get; set; } = [];
    public List<DueRowDto> InventoryDues { get; set; } = [];
    public List<ReceiptListDto> Receipts { get; set; } = [];
    public List<ReceiptListDto> PreviousReceipts { get; set; } = [];
    /// <summary>Desktop only: true when the server could not be reached and the dues come from the local cache.</summary>
    public bool FromCache { get; set; }
    /// <summary>Desktop only: when the cached dues shown were last downloaded from the server (UTC).</summary>
    public DateTime? CachedUtc { get; set; }
    /// <summary>Desktop only: last full download of the school's unpaid pay orders (UTC).</summary>
    public DateTime? LastFullPullUtc { get; set; }
}

public sealed class CollectPaymentRequest
{
    public int StudentID { get; set; }
    public int StudentClassID { get; set; }
    public int EducationYearID { get; set; }
    public int AccountID { get; set; }
    public DateTime? PaidDate { get; set; }
    public bool SendSms { get; set; }
    /// <summary>Free web push to the student's devices. Separate from <see cref="SendSms"/>; null (older apps / queued desktop receipts) = send.</summary>
    public bool? SendPush { get; set; }
    public string? StudentCode { get; set; }
    public List<CollectPaymentItem> Items { get; set; } = [];
    /// <summary>Idempotency key: one GUID per receipt made on the desktop. A retry with the same key never makes a second receipt.</summary>
    public Guid? ClientOpId { get; set; }
    /// <summary>Local (offline) receipt number shown/printed on the desktop, e.g. OFF-20261008-101500123.</summary>
    public string? OfflineRef { get; set; }
    /// <summary>When the money was actually taken on the desktop (local time); used as the paid date when no date was picked.</summary>
    public DateTime? OfflineCollectedAt { get; set; }
}

public sealed class CollectPaymentItem
{
    public int PayOrderID { get; set; }
    public decimal PaidAmount { get; set; }
}

public sealed class AddMorePayOrderRequest
{
    public int StudentID { get; set; }
    public int StudentClassID { get; set; }
    public int ClassID { get; set; }
    public int RoleID { get; set; }
    public string PayFor { get; set; } = "";
    public decimal Amount { get; set; }
    public decimal Discount { get; set; }
    public string? StudentCode { get; set; }
}

public sealed class SaveConcessionRequest
{
    public List<ConcessionItem> Items { get; set; } = [];
    public string? Reason { get; set; }
}

public sealed class ConcessionItem
{
    public int PayOrderID { get; set; }
    public decimal Discount { get; set; }
    public decimal LateFee { get; set; }
    public decimal LateFeeDiscount { get; set; }
    public bool SetLateFee { get; set; }
}

public sealed class ReceiptListDto
{
    public int MoneyReceiptID { get; set; }
    public string ReceiptNo { get; set; } = "";
    public decimal TotalAmount { get; set; }
    public DateTime PaidDate { get; set; }
    public DateTime CollectionDate { get; set; }
    public int EducationYearID { get; set; }
    public string? YearName { get; set; }
    public string? PrintedReceiptNo { get; set; }
    public string? ReceivedBy { get; set; }
    public string? PayFor { get; set; }
}

public sealed class ReceiptDetailDto
{
    public int MoneyReceiptID { get; set; }
    public string ReceiptNo { get; set; } = "";
    public DateTime PaidDate { get; set; }
    public DateTime CollectionDate { get; set; }
    public decimal TotalAmount { get; set; }
    public string? ReceivedBy { get; set; }
    public string? AccountName { get; set; }
    public string? PrintedReceiptNo { get; set; }
    public FeeStudentDto? Student { get; set; }
    public List<ReceiptLineDto> Lines { get; set; } = [];
    public List<ReceiptDueLineDto> RemainingDues { get; set; } = [];
}

public sealed class ReceiptLineDto
{
    public int PayOrderID { get; set; }
    public string Role { get; set; } = "";
    public string PayFor { get; set; } = "";
    public string? YearName { get; set; }
    public decimal Amount { get; set; }
    public decimal Discount { get; set; }
    public decimal PaidAmount { get; set; }
    public decimal Due { get; set; }
}

public sealed class ReceiptDueLineDto
{
    public string Role { get; set; } = "";
    public string PayFor { get; set; } = "";
    public string? YearName { get; set; }
    public DateTime EndDate { get; set; }
    public decimal PaidAmount { get; set; }
    public decimal Due { get; set; }
}

public sealed class PaymentSmsSettingDto
{
    public bool Active { get; set; }
    public int Balance { get; set; }
}

public sealed class PrintedReceiptRequest
{
    public int MoneyReceiptID { get; set; }
    public string? PrintedReceiptNo { get; set; }
}

public sealed class ExtraIncomeCategoryDto
{
    public int ExtraIncomeCategoryID { get; set; }
    public string Name { get; set; } = "";
}

public sealed class ExtraIncomeDto
{
    public int ExtraIncomeID { get; set; }
    public int ExtraIncomeCategoryID { get; set; }
    public string Category { get; set; } = "";
    public string? Details { get; set; }
    public decimal Amount { get; set; }
    public DateTime Date { get; set; }
    public string? ReceivedBy { get; set; }
}

public sealed class ExtraIncomeListDto
{
    public List<ExtraIncomeDto> Items { get; set; } = [];
    public decimal Total { get; set; }
}

public sealed class SaveExtraCategoryRequest
{
    public int ExtraIncomeCategoryID { get; set; }
    public string Name { get; set; } = "";
}

public sealed class SaveExtraIncomeRequest
{
    public int ExtraIncomeID { get; set; }
    public int ExtraIncomeCategoryID { get; set; }
    public decimal Amount { get; set; }
    public DateTime Date { get; set; }
    public string? Details { get; set; }
    public int AccountID { get; set; }
}

public sealed class ExpenseCategoryDto
{
    public int ExpenseCategoryID { get; set; }
    public string Name { get; set; } = "";
}

public sealed class ExpenseSubCategoryDto
{
    public int ExpenseSubCategoryID { get; set; }
    public int ExpenseCategoryID { get; set; }
    public string Name { get; set; } = "";
}

public sealed class ExpenseDto
{
    public int ExpenseID { get; set; }
    public int ExpenseCategoryID { get; set; }
    public int? ExpenseSubCategoryID { get; set; }
    public string Category { get; set; } = "";
    public string? SubCategory { get; set; }
    public string? Details { get; set; }
    public decimal Amount { get; set; }
    public DateTime Date { get; set; }
    public string? ReceivedBy { get; set; }
}

public sealed class ExpenseListDto
{
    public List<ExpenseDto> Items { get; set; } = [];
    public decimal Total { get; set; }
    public int TotalCount { get; set; }
}

public sealed class SaveExpenseCategoryRequest
{
    public int ExpenseCategoryID { get; set; }
    public string Name { get; set; } = "";
}

public sealed class SaveExpenseSubCategoryRequest
{
    public int ExpenseSubCategoryID { get; set; }
    public int ExpenseCategoryID { get; set; }
    public string Name { get; set; } = "";
}

public sealed class SaveExpenseRequest
{
    public int ExpenseID { get; set; }
    public int ExpenseCategoryID { get; set; }
    public int? ExpenseSubCategoryID { get; set; }
    public decimal Amount { get; set; }
    public DateTime Date { get; set; }
    public string? Details { get; set; }
    public int AccountID { get; set; }
}
