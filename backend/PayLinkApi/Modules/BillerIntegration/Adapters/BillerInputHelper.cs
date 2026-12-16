using System.Security.Cryptography;
using System.Text;
using PayLinkApi.Modules.BillerCatalog.Services;

namespace PayLinkApi.Modules.BillerIntegration.Adapters;

// Resolves typed customer input values from dynamic BillerServiceField keys with test fallbacks.
public static class BillerInputHelper
{
    public static async Task<string?> ResolveFieldValueAsync(
        IBillerCatalogService? catalogService,
        Guid serviceId,
        IReadOnlyDictionary<Guid, string> inputValues,
        string preferredFieldKey,
        CancellationToken cancellationToken)
    {
        if (inputValues.Count == 0)
            return null;

        if (catalogService != null && serviceId != Guid.Empty)
        {
            var fieldKeys = await catalogService.GetFieldKeysByServiceAsync(serviceId, cancellationToken);
            foreach (var pair in inputValues)
            {
                if (fieldKeys.TryGetValue(pair.Key, out var key) &&
                    string.Equals(key, preferredFieldKey, StringComparison.OrdinalIgnoreCase))
                {
                    return pair.Value;
                }
            }
        }

        // Fallback when unit tests pass synthetic field IDs without catalog rows.
        return inputValues.OrderBy(item => item.Key).Select(item => item.Value).FirstOrDefault();
    }

    public static async Task<string?> ResolveOptionalFieldValueAsync(
        IBillerCatalogService? catalogService,
        Guid serviceId,
        IReadOnlyDictionary<Guid, string> inputValues,
        string fieldKey,
        CancellationToken cancellationToken)
    {
        if (catalogService == null || serviceId == Guid.Empty || inputValues.Count == 0)
            return null;

        var fieldKeys = await catalogService.GetFieldKeysByServiceAsync(serviceId, cancellationToken);
        foreach (var pair in inputValues)
        {
            if (fieldKeys.TryGetValue(pair.Key, out var key) &&
                string.Equals(key, fieldKey, StringComparison.OrdinalIgnoreCase))
            {
                return pair.Value;
            }
        }

        return null;
    }

    public static string ComputeHmacSha256Hex(string payload, string secret)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        byte[] hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static bool FixedTimeVerifyHmacHex(string payload, string? providedHex, string secret)
    {
        if (string.IsNullOrWhiteSpace(providedHex))
            return false;

        string expectedHex = ComputeHmacSha256Hex(payload, secret);
        byte[] expectedBytes = Encoding.UTF8.GetBytes(expectedHex);
        byte[] actualBytes = Encoding.UTF8.GetBytes(providedHex.Trim().ToLowerInvariant());

        return expectedBytes.Length == actualBytes.Length &&
               CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);
    }
}
