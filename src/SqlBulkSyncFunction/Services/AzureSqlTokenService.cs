using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using Azure.Core;
using Azure.Identity;

namespace SqlBulkSyncFunction.Services;

public partial class AzureSqlTokenService(DefaultAzureCredential defaultAzureCredential) : IAzureSqlTokenService
{
    private const string AzureSqlResourceId = "https://database.windows.net/";
    private static readonly TimeSpan RefreshMargin = TimeSpan.FromMinutes(5);
    private readonly ConcurrentDictionary<string, AccessToken> _accessTokens = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Gets an Azure SQL access token for the tenant, reusing the cached token while it is valid for more than five minutes.
    /// Tokens are cached per tenant.
    /// </summary>
    public async Task<string> GetAccessToken(string tenantId)
    {
        var tenant = string.IsNullOrWhiteSpace(tenantId) ? null : tenantId;
        var cacheKey = tenant ?? string.Empty;

        if (_accessTokens.TryGetValue(cacheKey, out var cachedToken) && cachedToken.ExpiresOn > DateTimeOffset.UtcNow.Add(RefreshMargin))
        {
            return cachedToken.Token;
        }

        var accessToken = await defaultAzureCredential.GetTokenAsync(
            new TokenRequestContext(
                [AzureSqlResourceId],
                tenantId: tenant
                )
            );

        _accessTokens[cacheKey] = accessToken;
        return accessToken.Token;
    }
}
