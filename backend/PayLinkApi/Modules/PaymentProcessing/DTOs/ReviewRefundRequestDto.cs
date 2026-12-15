using System.ComponentModel.DataAnnotations;

namespace PayLinkApi.Modules.PaymentProcessing.DTOs;

/// <summary>Support decision for a pending refund request.</summary>
public sealed record ReviewRefundRequestDto
{
    [Required]
    public required bool Approve { get; init; }

    [StringLength(1000)]
    public string? Reason { get; init; }
}
