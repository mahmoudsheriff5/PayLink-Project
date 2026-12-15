namespace PayLink.Shared.Interfaces;

/// <summary>Creates or resolves an adapter for the supplied biller code.</summary>
public interface IBillerAdapterFactory
{
    IBillerAdapter GetAdapter(string billerCode);
}
