using PayLink.Shared.Interfaces;

namespace PayLinkApi.Modules.BillerIntegration.Adapters;

// Associates an IBillerAdapter implementation with its unique biller code for DI factory resolution.
public interface INamedBillerAdapter : IBillerAdapter
{
    string BillerCode { get; }
}
