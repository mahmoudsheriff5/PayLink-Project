using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.AccountsWallet.DTOs;
using PayLinkApi.Modules.AccountsWallet.Services;
using PayLink.Shared.Interfaces;

namespace PayLinkApi.Modules.AccountsWallet.Controllers;

// Exposes wallet balance, transaction history, and top-up API endpoints.
[ApiController]
[Route("api/wallets")]
[Authorize(Roles = "CUSTOMER")]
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

    // Prevents a customer from reading or moving funds in another customer's wallet.
    private bool IsOwnCustomer(Guid customerId)
    {
        return Guid.TryParse(User.FindFirst("customer_id")?.Value, out var authenticatedId)
            && authenticatedId == customerId;
    }

    // GET: api/wallets/{customerId}
    [HttpGet("{customerId:guid}")]
    public async Task<IActionResult> GetBalance(Guid customerId)
    {
        if (!IsOwnCustomer(customerId))
            return Forbid();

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
        if (!IsOwnCustomer(customerId))
            return Forbid();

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
        if (!IsOwnCustomer(customerId))
            return Forbid();

        // Agent cash must use the separately authenticated AGENT endpoint.
        if (!string.Equals(request.Method, "SIMULATED_CARD", StringComparison.OrdinalIgnoreCase) ||
            request.AgentId != null)
            return BadRequest("Customer top-ups support SIMULATED_CARD only. Use the agent cash endpoint for cash deposits.");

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
            var error = new
            {
                result.ErrorCode,
                result.ErrorMessage,
                TopUpId = result.Data == Guid.Empty ? (Guid?)null : result.Data
            };

            // A manually blocked customer receives HTTP 403.
            if (result.ErrorCode == "CUSTOMER_MANUALLY_BLOCKED")
                return StatusCode(403, error);

            return BadRequest(error);
        }


        return Ok(new
        {
            TopUpId = result.Data,
            Status = "SUCCESS"
        });
    }

    // POST: api/wallets/{customerId}/withdrawals
    [HttpPost("{customerId:guid}/withdrawals")]
    public async Task<IActionResult> Withdraw(
        Guid customerId,
        [FromBody] WithdrawRequest request)
    {
        if (!IsOwnCustomer(customerId))
            return Forbid();

        var wallet = await FindCustomerWalletAsync(customerId);

        if (wallet == null || wallet.Id != request.WalletId)
            return NotFound("Customer wallet not found.");

        var result = await _walletService.WithdrawFundsAsync(
            wallet.Id,
            request.Amount,
            request.IdempotencyKey);

        if (!result.IsSuccess)
        {
            var statusCode = result.ErrorCode switch
            {
                "INSUFFICIENT_FUNDS" => StatusCodes.Status409Conflict,
                "IDEMPOTENCY_CONFLICT" => StatusCodes.Status409Conflict,
                "INVALID_INPUT" => StatusCodes.Status400BadRequest,
                _ => StatusCodes.Status400BadRequest
            };

            return StatusCode(statusCode, new
            {
                result.ErrorCode,
                result.ErrorMessage
            });
        }

        return Ok(new
        {
            WithdrawalId = result.Data,
            Status = "SUCCESS"
        });
    }
}