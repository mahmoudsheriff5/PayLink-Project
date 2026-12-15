using System.ComponentModel.DataAnnotations;

namespace PayLinkApi.Modules.PaymentProcessing.DTOs;

/// <summary>Request data for confirming payment of an inquired bill.</summary>
public sealed record PayBillRequestDto
{
    [Required]
    public required Guid ServiceId { get; init; }

    public Guid? CustomerId { get; init; }

    [Required]
    public required Dictionary<Guid, string> InputValues { get; init; }
}
