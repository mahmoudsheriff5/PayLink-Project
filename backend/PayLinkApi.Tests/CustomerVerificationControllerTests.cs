using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using PayLinkApi.Modules.AccountsWallet.Controllers;
using PayLink.Shared.DTOs;
using PayLink.Shared.Interfaces;
using Xunit;

// Tests that verification results are translated into the correct HTTP responses.
public class CustomerVerificationControllerTests
{
    private sealed class FakeVerificationService : ICustomerVerificationService
    {
        private readonly WalletResult<decimal> _result;

        public FakeVerificationService(WalletResult<decimal> result)
        {
            _result = result;
        }

        public Task<WalletResult<decimal>> UpgradeAsync(Guid customerId)
            => Task.FromResult(_result);
    }

    private static (
        CustomerVerificationController Controller,
        Guid CustomerId) CreateController(WalletResult<decimal> result)
    {
        var customerId = Guid.NewGuid();

        var identity = new ClaimsIdentity(
            new[]
            {
                new Claim("customer_id", customerId.ToString())
            },
            "Test");

        var controller = new CustomerVerificationController(
            new FakeVerificationService(result));

        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(identity)
            }
        };

        return (controller, customerId);
    }

    [Fact]
    public async Task Upgrade_EligibleCustomer_Returns200()
    {
        var (controller, customerId) = CreateController(
            new WalletResult<decimal>(true, 30000m, null, null));

        var result = await controller.Upgrade(customerId);

        Assert.IsType<OkObjectResult>(result);
    }

    [Fact]
    public async Task Upgrade_InsufficientPayments_Returns400()
    {
        var (controller, customerId) = CreateController(
            new WalletResult<decimal>(
                false,
                0m,
                "INSUFFICIENT_COMPLETED_PAYMENTS",
                "At least 7 completed payments are required."));

        var result = await controller.Upgrade(customerId);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task Upgrade_InsufficientAccountAge_Returns400()
    {
        var (controller, customerId) = CreateController(
            new WalletResult<decimal>(
                false,
                0m,
                "INSUFFICIENT_ACCOUNT_AGE",
                "Your account must be registered for at least 30 days."));

        var result = await controller.Upgrade(customerId);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task Upgrade_AlreadyVerified_Returns409()
    {
        var (controller, customerId) = CreateController(
            new WalletResult<decimal>(
                false,
                0m,
                "ALREADY_VERIFIED",
                "Your account is already verified."));

        var result = await controller.Upgrade(customerId);

        Assert.IsType<ConflictObjectResult>(result);
    }
}