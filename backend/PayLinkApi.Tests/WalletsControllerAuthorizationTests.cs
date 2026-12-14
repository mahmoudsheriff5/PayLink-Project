using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pomelo.EntityFrameworkCore.MySql.Infrastructure;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.AccountsWallet.Controllers;
using PayLinkApi.Modules.AccountsWallet.DTOs;
using Xunit;

public class WalletsControllerAuthorizationTests
{
    [Fact]
    public async Task GetBalance_DifferentCustomer_ReturnsForbid()
    {
        var (controller, requestedCustomerId) = CreateController();

        var result = await controller.GetBalance(requestedCustomerId);

        Assert.IsType<ForbidResult>(result);
    }

    [Fact]
    public async Task GetTransactions_DifferentCustomer_ReturnsForbid()
    {
        var (controller, requestedCustomerId) = CreateController();

        var result = await controller.GetTransactions(requestedCustomerId);

        Assert.IsType<ForbidResult>(result);
    }

    [Fact]
    public async Task TopUp_DifferentCustomer_ReturnsForbidBeforeCallingService()
    {
        var (controller, requestedCustomerId) = CreateController();
        var request = new TopUpRequest(Guid.NewGuid(), null, 50m, "SIMULATED_CARD", "auth-test-key");

        var result = await controller.TopUp(requestedCustomerId, request);

        Assert.IsType<ForbidResult>(result);
    }

    [Fact]
    public async Task Withdraw_DifferentCustomer_ReturnsForbidBeforeCallingService()
    {
        var (controller, requestedCustomerId) = CreateController();
        var request = new WithdrawRequest
        {
            WalletId = Guid.NewGuid(),
            Amount = 50m,
            IdempotencyKey = "auth-test-key"
        };

        var result = await controller.Withdraw(requestedCustomerId, request);

        Assert.IsType<ForbidResult>(result);
    }

    private static (WalletsController Controller, Guid RequestedCustomerId) CreateController()
    {
        var authenticatedCustomerId = Guid.NewGuid();
        var requestedCustomerId = Guid.NewGuid();
        var options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseMySql(
                "Server=127.0.0.1;Port=3306;Database=paylink_auth_test;User=test;Password=test;",
                new MySqlServerVersion(new Version(8, 0, 0)))
            .Options;
        var db = new PayLinkDbContext(options);
        var controller = new WalletsController(db, null!, null!)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                    [
                        new Claim("role", "CUSTOMER"),
                        new Claim("customer_id", authenticatedCustomerId.ToString())
                    ], "unit-test"))
                }
            }
        };

        return (controller, requestedCustomerId);
    }
}
