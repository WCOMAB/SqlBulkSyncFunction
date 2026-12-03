using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using Azure.Identity;
using SqlBulkSyncFunction.Services;
using Xunit;

namespace SqlBulkSyncFunction.Tests;

public class AzureSqlTokenServiceTests
{
    private sealed class FakeCredential(TimeSpan lifetime) : DefaultAzureCredential
    {
        public List<string> Requests { get; } = [];

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken = default)
        {
            Requests.Add(requestContext.TenantId ?? "<default>");
            return ValueTask.FromResult(new AccessToken($"token-{Requests.Count}-{requestContext.TenantId}", DateTimeOffset.UtcNow.Add(lifetime)));
        }

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken = default)
            => GetTokenAsync(requestContext, cancellationToken).AsTask().GetAwaiter().GetResult();
    }

    [Fact]
    public async Task ReusesTokenWhileValid()
    {
        var credential = new FakeCredential(TimeSpan.FromHours(1));
        var service = new AzureSqlTokenService(credential);

        var first = await service.GetAccessToken("tenant-a");
        var second = await service.GetAccessToken("tenant-a");

        Assert.Equal(first, second);
        Assert.Single(credential.Requests);
    }

    [Fact]
    public async Task RefreshesTokenThatExpiresWithinFiveMinutes()
    {
        var credential = new FakeCredential(TimeSpan.FromMinutes(4));
        var service = new AzureSqlTokenService(credential);

        var first = await service.GetAccessToken("tenant-a");
        var second = await service.GetAccessToken("tenant-a");

        Assert.NotEqual(first, second);
        Assert.Equal(2, credential.Requests.Count);
    }

    [Fact]
    public async Task CachesTokensPerTenant()
    {
        var credential = new FakeCredential(TimeSpan.FromHours(1));
        var service = new AzureSqlTokenService(credential);

        var tenantA = await service.GetAccessToken("tenant-a");
        var tenantB = await service.GetAccessToken("tenant-b");
        var defaultTenant = await service.GetAccessToken(null);

        Assert.Equal(tenantA, await service.GetAccessToken("TENANT-A"));
        Assert.Equal(tenantB, await service.GetAccessToken("tenant-b"));
        Assert.Equal(defaultTenant, await service.GetAccessToken(" "));
        Assert.Equal(["tenant-a", "tenant-b", "<default>"], credential.Requests);
    }
}
