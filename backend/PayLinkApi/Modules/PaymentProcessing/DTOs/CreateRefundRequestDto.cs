using System.ComponentModel.DataAnnotations;

namespace PayLinkApi.Modules.PaymentProcessing.DTOs;

/// <summary>Customer's reason for requesting a refund of a completed payment.</summary>
public sealed record CreateRefundRequestDto
{
    [Required]
    [StringLength(1000, MinimumLength = 3)]
    public required string Reason { get; init; }
}
