using Microsoft.EntityFrameworkCore;
using PayLink.Shared.Interfaces;
using PayLinkApi.Infrastructure;

namespace PayLinkApi.Modules.PaymentProcessing.Services;

// Provides completed-payment counts for customer verification upgrades (US-02).
public sealed class PaymentHistoryService : IPaymentHistoryService
{
    private readonly PayLinkDbContext _db;

    public PaymentHistoryService(PayLinkDbContext db)
    {
        _db = db;
    }

    public Task<int> GetCompletedPaymentCountAsync(Guid customerId)
    {
        return _db.Payments
            .AsNoTracking()
            .CountAsync(p => p.CustomerId == customerId && p.Status == "COMPLETED");
    }
}
