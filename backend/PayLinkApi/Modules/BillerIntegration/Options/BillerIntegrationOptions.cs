namespace PayLinkApi.Modules.BillerIntegration.Options;

public sealed class BillerIntegrationOptions
{
    public BillerEndpointOptions ElectroCo { get; set; } = new()
    {
        BaseUrl = "http://mock-electroco:8080",
        Secret = "electroco-v2-shared-secret",
        TimeoutSeconds = 10
    };

    public BillerEndpointOptions AquaCo { get; set; } = new()
    {
        BaseUrl = "http://mock-aquaco:8080",
        TimeoutSeconds = 10
    };

    public BillerEndpointOptions TopUpNet { get; set; } = new()
    {
        BaseUrl = "http://mock-topupnet:8080",
        Secret = "topupnet-callback-secret",
        CallbackUrl = "http://api:8080/api/callbacks/topupnet",
        TimeoutSeconds = 10
    };

    // Default US-13 retry schedule: 1 min, 5 min, 15 min.
    public int[] RetryDelaysSeconds { get; set; } = [60, 300, 900];
    public int RetryPollIntervalSeconds { get; set; } = 15;
}

public sealed class BillerEndpointOptions
{
    public string BaseUrl { get; set; } = string.Empty;
    public string Secret { get; set; } = string.Empty;
    public string CallbackUrl { get; set; } = string.Empty;
    public int TimeoutSeconds { get; set; } = 10;
}
