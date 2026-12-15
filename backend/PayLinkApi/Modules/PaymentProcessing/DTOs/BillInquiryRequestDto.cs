using System.ComponentModel.DataAnnotations;

namespace PayLinkApi.Modules.PaymentProcessing.DTOs;

/// <summary>Request data for a bill inquiry.</summary>
public sealed record BillInquiryRequestDto
{
    [Required]
    public required Guid ServiceId { get; init; }

    [Required]
    public required Dictionary<Guid, string> InputValues { get; init; }
}
