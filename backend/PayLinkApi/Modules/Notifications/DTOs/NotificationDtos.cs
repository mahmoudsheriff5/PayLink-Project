namespace PayLinkApi.Modules.Notifications.DTOs;

public sealed record NotificationDto(
    Guid Id,
    Guid? PaymentId,
    Guid RecipientUserId,
    string Channel,
    string Status,
    string Message,
    int AttemptCount,
    DateTime? NextRetryAt,
    string? LastError,
    DateTime CreatedAt,
    DateTime UpdatedAt);

public sealed record NotificationDeliveryResult(
    bool IsSuccess,
    string? ErrorMessage = null);
