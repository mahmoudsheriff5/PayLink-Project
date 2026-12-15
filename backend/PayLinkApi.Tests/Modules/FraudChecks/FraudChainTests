using PayLink.Shared.DTOs;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.AccountsWallet.Entities;
using PayLinkApi.Modules.FraudChecks.Handlers;

namespace PayLinkApi.Tests.Modules.FraudChecks;

public class FraudChainTests
{
    [Fact]
    public async Task AccountBlockHandler_RejectsBlockedUser_WithoutCallingNextHandler()
    {
        var context = CreateContext(userStatus: "BLOCKED");
        var next = new RecordingHandler();
        var handler = new AccountBlockCheckHandler();
        handler.SetNext(next);

        var result = await handler.HandleAsync(context);

        Assert.False(result.Passed);
        Assert.Equal("ACCOUNT_BLOCKED", result.Reason);
        Assert.False(next.WasCalled);
    }

    [Fact]
    public async Task AccountBlockHandler_PassesActiveUser_ToNextHandler()
    {
        var context = CreateContext(userStatus: "ACTIVE");
        var next = new RecordingHandler();
        var handler = new AccountBlockCheckHandler();
        handler.SetNext(next);

        var result = await handler.HandleAsync(context);

        Assert.True(result.Passed);
        Assert.True(next.WasCalled);
    }

    private static FraudCheckContext CreateContext(string userStatus)
    {
        var user = new User { Id = Guid.NewGuid(), Status = userStatus };
        var customer = new Customer { UserId = user.Id, User = user };
        return new FraudCheckContext
        {
            DbContext = null!,
            Customer = customer,
            CustomerId = user.Id,
            TotalAmount = 50m,
            NowUtc = DateTime.UtcNow
        };
    }

    private sealed class RecordingHandler : FraudCheckHandler
    {
        public bool WasCalled { get; private set; }

        public override Task<FraudCheckResult> HandleAsync(FraudCheckContext context)
        {
            WasCalled = true;
            return Task.FromResult(new FraudCheckResult(true, null));
        }
    }
}
