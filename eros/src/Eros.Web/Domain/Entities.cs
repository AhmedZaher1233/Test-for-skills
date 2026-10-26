namespace Eros.Web.Domain;

public enum Role { Employee, Manager, HrOfficer, Admin }
public enum UserStatus { Active, Inactive }
public enum RequestType { Leave, Order, Document }

public enum RequestStatus
{
    Draft, PendingManager, PendingHr, PendingAdmin, Returned,
    Approved, Rejected, Cancelled, Ordered, Delivered, Completed
}

public enum ApprovalStep { None, Manager, Hr, Admin }
public enum LeaveType { Annual, Sick, Unpaid }
public enum DocumentType { SalaryCertificate, ExperienceLetter, EmbassyLetter }
public enum DocumentLanguage { En, Ar }
public enum DeliveryLocation { CairoHq, AlexandriaBranch, Remote }
public enum CatalogCategory { It, OfficeSupplies, Furniture }
public enum AttachmentKind { Supporting, IssuedDocument }

public static class Statuses
{
    public static readonly RequestStatus[] Pending =
        [RequestStatus.PendingManager, RequestStatus.PendingHr, RequestStatus.PendingAdmin];

    public static readonly RequestStatus[] Open =
        [RequestStatus.Draft, RequestStatus.PendingManager, RequestStatus.PendingHr, RequestStatus.PendingAdmin, RequestStatus.Returned];

    public static bool IsPending(RequestStatus s) => Pending.Contains(s);
}

public class Department
{
    public int Id { get; set; }
    public string NameEn { get; set; } = "";
    public string NameAr { get; set; } = "";
    public string Name(string lang) => lang == "ar" ? NameAr : NameEn;
}

public class User
{
    public int Id { get; set; }
    public string EmployeeNo { get; set; } = "";
    public string NameEn { get; set; } = "";
    public string? NameAr { get; set; }
    public string Email { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    /// <summary>Previous password hashes, newest first, newline separated (max 3 incl. current).</summary>
    public string PasswordHistory { get; set; } = "";
    public Role Role { get; set; }
    public int DepartmentId { get; set; }
    public Department? Department { get; set; }
    public string JobTitle { get; set; } = "";
    public int? ManagerId { get; set; }
    public User? Manager { get; set; }
    public DateOnly HireDate { get; set; }
    public UserStatus Status { get; set; } = UserStatus.Active;
    public string Language { get; set; } = "en";
    public int FailedAttempts { get; set; }
    public DateTime? LockedUntil { get; set; }
    public DateTime CreatedAt { get; set; }

    public string Name(string lang) => lang == "ar" && !string.IsNullOrWhiteSpace(NameAr) ? NameAr! : NameEn;
}

public class LeaveBalance
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public int Year { get; set; }
    public LeaveType LeaveType { get; set; }
    public decimal Entitlement { get; set; }
    public decimal CarryOver { get; set; }
    /// <summary>Days used before the system went live (opening balance, no request records).</summary>
    public decimal OpeningUsed { get; set; }
}

public class Request
{
    public int Id { get; set; }
    public string RequestNo { get; set; } = "";
    public RequestType Type { get; set; }
    public int OwnerId { get; set; }
    public User? Owner { get; set; }
    public RequestStatus Status { get; set; }
    public ApprovalStep CurrentStep { get; set; }
    public int? CurrentApproverId { get; set; }
    public User? CurrentApprover { get; set; }
    public int Version { get; set; } = 1;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? SubmittedAt { get; set; }
    public DateTime? StepEnteredAt { get; set; }
    public DateTime? FinalDecisionAt { get; set; }
    public bool Escalated { get; set; }
    public string? ReturnComment { get; set; }

    public LeaveDetail? Leave { get; set; }
    public OrderDetail? Order { get; set; }
    public DocumentDetail? Document { get; set; }
    public List<OrderLine> Lines { get; set; } = [];
    public List<Attachment> Attachments { get; set; } = [];
    public List<AuditEntry> Audit { get; set; } = [];
}

public class LeaveDetail
{
    public int RequestId { get; set; }
    public LeaveType? LeaveType { get; set; }
    public DateOnly? StartDate { get; set; }
    public DateOnly? EndDate { get; set; }
    public bool HalfDay { get; set; }
    public decimal WorkingDays { get; set; }
    public string? Reason { get; set; }
    public string? ContactPhone { get; set; }
    public string? CancelReason { get; set; }
}

public class OrderDetail
{
    public int RequestId { get; set; }
    public DeliveryLocation? Location { get; set; }
    public string? HomeAddress { get; set; }
    public DateOnly? NeededBy { get; set; }
    public string? Justification { get; set; }
    public decimal Subtotal { get; set; }
    public decimal Vat { get; set; }
    public decimal Total { get; set; }
    public string? SupplierRef { get; set; }
    public DateOnly? DeliveryDate { get; set; }
}

public class OrderLine
{
    public int Id { get; set; }
    public int RequestId { get; set; }
    public int CatalogItemId { get; set; }
    public CatalogItem? CatalogItem { get; set; }
    public decimal UnitPrice { get; set; }
    public int Quantity { get; set; }
    public decimal LineTotal { get; set; }
}

public class DocumentDetail
{
    public int RequestId { get; set; }
    public DocumentType? DocumentType { get; set; }
    public DocumentLanguage? Language { get; set; }
    public string? AddressedTo { get; set; }
    public string? Purpose { get; set; }
    public int Copies { get; set; } = 1;
    public bool IncludeSalary { get; set; }
}

public class CatalogItem
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public string NameEn { get; set; } = "";
    public string NameAr { get; set; } = "";
    public CatalogCategory Category { get; set; }
    public decimal UnitPrice { get; set; }
    public int MaxPerOrder { get; set; }
    public bool Active { get; set; } = true;
    public string Name(string lang) => lang == "ar" && !string.IsNullOrWhiteSpace(NameAr) ? NameAr : NameEn;
}

public class Holiday
{
    public int Id { get; set; }
    public DateOnly Date { get; set; }
    public string NameEn { get; set; } = "";
    public string NameAr { get; set; } = "";
    public string Name(string lang) => lang == "ar" && !string.IsNullOrWhiteSpace(NameAr) ? NameAr : NameEn;
}

public class Attachment
{
    public int Id { get; set; }
    public int RequestId { get; set; }
    public Request? Request { get; set; }
    public AttachmentKind Kind { get; set; }
    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "";
    public long SizeBytes { get; set; }
    public string StoragePath { get; set; } = "";
    public int UploadedById { get; set; }
    public DateTime UploadedAt { get; set; }
}

public class AuditEntry
{
    public int Id { get; set; }
    public int RequestId { get; set; }
    public string Action { get; set; } = "";
    /// <summary>Null when the action was performed by the system.</summary>
    public int? ActorId { get; set; }
    public User? Actor { get; set; }
    public RequestStatus? FromStatus { get; set; }
    public RequestStatus? ToStatus { get; set; }
    public string? Comment { get; set; }
    /// <summary>Extra structured data, e.g. "fromUserId|toUserId" for escalation.</summary>
    public string? Meta { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class Notification
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public int RequestId { get; set; }
    public Request? Request { get; set; }
    public string Event { get; set; } = "";
    public bool Read { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class EmailMessage
{
    public int Id { get; set; }
    public string To { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Body { get; set; } = "";
    public string Language { get; set; } = "en";
    public DateTime SentAt { get; set; }
}

public class UserSession
{
    public string Id { get; set; } = "";
    public int UserId { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime LastActivityAt { get; set; }
    public bool Revoked { get; set; }
}

public class NumberSequence
{
    public string Prefix { get; set; } = "";
    public int Year { get; set; }
    public int Last { get; set; }
}
