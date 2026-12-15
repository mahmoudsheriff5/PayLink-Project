using Microsoft.EntityFrameworkCore;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.PaymentProcessing.Entities;
using PayLinkApi.Modules.PaymentProcessing.States;

namespace PayLinkApi.Modules.PaymentProcessing.Services;

public sealed class PaymentStateMachine : IPaymentStateMachine
{
    private readonly PayLinkDbContext _db;
    private readonly IReadOnlyDictionary<PaymentStatus, IPaymentState> _states;

    public PaymentStateMachine(PayLinkDbContext db, IEnumerable<IPaymentState> states)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(states);

        _db = db;
        _states = states.ToDictionary(state => state.Status);

        if (_states.Count != Enum.GetValues<PaymentStatus>().Length)
            throw new InvalidOperationException("Every payment state must be registered exactly once.");
    }

    public async Task TransitionAsync(
        Guid paymentId,
        PaymentStatus targetStatus,
        string? reason = null,
        Guid? changedByUserId = null,
        CancellationToken cancellationToken = default)
    {
        if (paymentId == Guid.Empty)
            throw new ArgumentException("Payment ID cannot be empty.", nameof(paymentId));

        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);

        var payment = await _db.Payments
            .FromSqlInterpolated(
                $"SELECT * FROM payments WHERE id = {paymentId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);

        if (payment == null)
            throw new KeyNotFoundException($"Payment '{paymentId}' does not exist.");

        await _db.Entry(payment).ReloadAsync(cancellationToken);

        string targetValue = Enum.IsDefined(targetStatus)
            ? PaymentStatusStorage.Format(targetStatus)
            : targetStatus.ToString();

        if (!PaymentStatusStorage.TryParse(payment.Status, out var currentStatus) ||
            !_states.TryGetValue(currentStatus, out var currentState) ||
            !currentState.CanTransitionTo(targetStatus))
        {
            throw new InvalidPaymentTransitionException(payment.Status, targetValue);
        }

        var changedAt = DateTime.UtcNow;
        payment.Status = targetValue;
        payment.UpdatedAt = changedAt;
        _db.PaymentStatusHistory.Add(new PaymentStatusHistory
        {
            PaymentId = payment.Id,
            FromStatus = PaymentStatusStorage.Format(currentStatus),
            ToStatus = targetValue,
            Reason = reason,
            ChangedByUserId = changedByUserId,
            ChangedAt = changedAt
        });

        await _db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}
