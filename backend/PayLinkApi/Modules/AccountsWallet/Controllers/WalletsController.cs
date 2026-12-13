using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.AccountsWallet.DTOs;
using PayLinkApi.Modules.AccountsWallet.Services;
using PayLink.Shared.Interfaces;

namespace PayLinkApi.Modules.AccountsWallet.Controllers;

// Exposes wallet balance, transaction history, and top-up API endpoints.
[ApiController]
[Route("api/wallets")]
public class WalletsController : ControllerBase
{
    private readonly PayLinkDbContext _db;
    private readonly IWalletService _walletService;
    private readonly IWalletTopUpService _topUpService;

    public WalletsController(
        PayLinkDbContext db,
        IWalletService walletService,
        IWalletTopUpService topUpService)
    {
        _db = db;
        _walletService = walletService;
        _topUpService = topUpService;
    }

    // Finds the customer's wallet using their user ID.
    private async Task<PayLinkApi.Modules.AccountsWallet.Entities.Wallet?>
        FindCustomerWalletAsync(Guid customerId)
    {
        return await _db.Wallets.FirstOrDefaultAsync(w =>
            w.OwnerUserId == customerId &&
            w.WalletType == "CUSTOMER");
    }

    // GET: api/wallets/{customerId}
    [HttpGet("{customerId:guid}")]
    public async Task<IActionResult> GetBalance(Guid customerId)
    {
        var wallet = await FindCustomerWalletAsync(customerId);

        if (wallet == null)
            return NotFound("Customer wallet not found.");

        var result = await _walletService.GetBalanceAsync(wallet.Id);

        if (!result.IsSuccess)
            return BadRequest(new
            {
                result.ErrorCode,
                result.ErrorMessage
            });

        return Ok(result.Data);
    }

    // GET: api/wallets/{customerId}/transactions
    [HttpGet("{customerId:guid}/transactions")]
    public async Task<IActionResult> GetTransactions(Guid customerId)
    {
        var wallet = await FindCustomerWalletAsync(customerId);

        if (wallet == null)
            return NotFound("Customer wallet not found.");

        var transactions = await _db.LedgerEntries
            .AsNoTracking()
            .Where(e => e.WalletId == wallet.Id)
            .OrderByDescending(e => e.CreatedAt)
            .Take(100)
            .Select(e => new
            {
                e.Id,
                e.EntryType,
                e.BalanceBucket,
                e.Amount,
                e.PaymentId,
                e.TopUpId,
                e.CreatedAt
            })
            .ToListAsync();

        return Ok(transactions);
    }

    // POST: api/wallets/{customerId}/top-ups
    [HttpPost("{customerId:guid}/top-ups")]
    public async Task<IActionResult> TopUp(
        Guid customerId,
        [FromBody] TopUpRequest request)
    {
        var wallet = await FindCustomerWalletAsync(customerId);

        if (wallet == null || wallet.Id != request.WalletId)
            return NotFound("Customer wallet not found.");

        var result = await _topUpService.TopUpAsync(
            customerId,
            request.WalletId,
            request.AgentId,
            request.Amount,
            request.Method,
            request.IdempotencyKey,
            request.SimulateDecline
        );

        if (!result.IsSuccess)
        {
            return BadRequest(new
            {
                result.ErrorCode,
                result.ErrorMessage,
                TopUpId = result.Data == Guid.Empty ? (Guid?)null : result.Data
            });
        }

        return Ok(new
        {
            TopUpId = result.Data,
            Status = "SUCCESS"
        });
    }
}