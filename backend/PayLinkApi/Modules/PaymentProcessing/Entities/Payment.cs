using PayLinkApi.Modules.AccountsWallet.Entities;

namespace PayLinkApi.Modules.PaymentProcessing.Entities;

// Stores a bill payment transaction, its monetary breakdown, lifecycle status, and idempotency metadata.
public class Payment
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string ReferenceCode { get; set; } = string.Empty;
    public string IdempotencyKey { get; set; } = string.Empty;
    public string RequestPayloadHash { get; set; } = string.Empty;

    public Guid CustomerId { get; set; }
    public Guid? AgentId { get; set; }
    public Guid WalletId { get; set; }
    public Guid ServiceId { get; set; }

    public decimal BillAmount { get; set; }
    public decimal FeeAmount { get; set; }
    public decimal TotalAmount { get; set; }
    public decimal CommissionAmount { get; set; }

    public string Status { get; set; } = "INITIATED";
    public string? BillerReference { get; set; }
    public string? FailureReason { get; set; }

    public int RetryCount { get; set; }
    public DateTime? NextRetryAt { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public Customer Customer { get; set; } = null!;
    public Agent? Agent { get; set; }
    public Wallet Wallet { get; set; } = null!;

    public ICollection<PaymentInputValue> InputValues { get; set; } = new List<PaymentInputValue>();
    public ICollection<PaymentStatusHistory> StatusHistory { get; set; } = new List<PaymentStatusHistory>();
    public ICollection<RefundRequest> RefundRequests { get; set; } = new List<RefundRequest>();
    public ICollection<LedgerEntry> LedgerEntries { get; set; } = new List<LedgerEntry>();
}
