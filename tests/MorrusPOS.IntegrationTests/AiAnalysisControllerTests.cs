using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MorrusPOS.Application.Common.Interfaces;
using MorrusPOS.Application.Features.Analytics;
using MorrusPOS.Infrastructure.Options;
using MorrusPOS.Infrastructure.Persistence;

namespace MorrusPOS.IntegrationTests;

public class AiAnalysisControllerTests : IClassFixture<WebApplicationFactory<Program>>
{
    private const string Url = "/api/analytics/analysis";
    private static readonly AnalyticsFilters Filters = new(new DateTime(2026, 2, 1), new DateTime(2026, 2, 2), null);
    private readonly WebApplicationFactory<Program> _factory;

    public AiAnalysisControllerTests(WebApplicationFactory<Program> factory) => _factory = factory;

    private static HttpClient Client(WebApplicationFactory<Program> factory, string? role, Guid? business)
    {
        var client = factory.CreateClient();
        if (role != null)
        {
            using var scope = factory.Services.CreateScope();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
                scope.ServiceProvider.GetRequiredService<IJwtTokenService>()
                    .GenerateAccessToken(Guid.NewGuid(), null, role, business, "Active", DateTime.UtcNow.AddYears(1)));
        }
        return client;
    }

    [Theory]
    [InlineData(null, 401)]
    [InlineData("Kasir", 403)]
    [InlineData("Keuangan", 403)]
    [InlineData("Gudang", 403)]
    [InlineData("KepalaCabang", 403)]
    public async Task Analyze_Should_RejectUnauthorizedRoles(string? role, int expected)
    {
        using var client = Client(_factory, role, Guid.NewGuid());
        (await client.PostAsJsonAsync(Url, Filters)).StatusCode.Should().Be((HttpStatusCode)expected);
    }

    [Theory]
    [InlineData("Owner")]
    [InlineData("Admin")]
    public async Task Analyze_Should_UseRealTenantValidationAndReturnEmptyResultWithoutProvider(string role)
    {
        using var client = Client(_factory, role, Guid.NewGuid());
        var response = await client.PostAsJsonAsync(Url, Filters);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        var result = (await response.Content.ReadFromJsonAsync<AiAnalysisDto>())!;
        result.Status.Should().Be("no_activity");
        result.Recommendations.Should().BeEmpty();
        result.Analytics.Current.Outlets.Should().BeEmpty();
        result.Analytics.Previous.Outlets.Should().BeEmpty();

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var foreignOutlet = await db.Outlets.AsNoTracking().Select(row => row.Id).FirstAsync();
        var rejected = await client.PostAsJsonAsync(Url, Filters with { OutletId = foreignOutlet });
        rejected.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await rejected.Content.ReadAsStringAsync()).Should().NotContain(foreignOutlet.ToString());
    }

    [Fact]
    public async Task Analyze_Should_RejectMissingBusinessAndInvalidDates()
    {
        using var missingBusiness = Client(_factory, "Owner", null);
        (await missingBusiness.PostAsJsonAsync(Url, Filters)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        using var client = Client(_factory, "Owner", Guid.NewGuid());
        (await client.PostAsJsonAsync(Url, Filters with { StartDate = null })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await client.PostAsJsonAsync(Url, Filters with { EndDate = Filters.StartDate!.Value.AddDays(-1) }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Analyze_Should_EnforceSharedBusinessQuotaAcrossUsersAndIsolateOtherBusinesses()
    {
        using var client = Client(_factory, "Owner", Guid.NewGuid());
        // Reuse the same business claim with another user's token to verify this is not a per-user limit.
        using var scope = _factory.Services.CreateScope();
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        var business = Guid.NewGuid();
        for (var i = 0; i < 5; i++)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
                jwt.GenerateAccessToken(Guid.NewGuid(), null, i % 2 == 0 ? "Owner" : "Admin", business, "Active", DateTime.UtcNow.AddYears(1)));
            (await client.PostAsJsonAsync(Url, Filters)).StatusCode.Should().Be(HttpStatusCode.OK);
        }
        var rejected = await client.PostAsJsonAsync(Url, Filters);
        rejected.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        rejected.Headers.RetryAfter.Should().NotBeNull();
        using var other = Client(_factory, "Owner", Guid.NewGuid());
        (await other.PostAsJsonAsync(Url, Filters)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData(200, 200)]
    [InlineData(429, 429)]
    [InlineData(401, 503)]
    [InlineData(500, 503)]
    [InlineData(502, 502)]
    [InlineData(504, 504)]
    public async Task Analyze_Should_UseConfiguredHttpClientAndSanitizeErrors(int providerStatus, int expected)
    {
        var handler = new ProviderHandler(providerStatus);
        using var factory = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IAnalyticsService>();
            services.AddScoped<IAnalyticsService, FixedAnalytics>();
            services.Configure<AnalyticsAiOptions>(o =>
            {
                o.Enabled = true; o.BaseUrl = "https://provider.example/v1"; o.Model = "test-model"; o.ApiKey = "test-private-key";
            });
            services.AddHttpClient<IAiAnalysisService, MorrusPOS.Infrastructure.Services.AiAnalysisService>()
                .ConfigurePrimaryHttpMessageHandler(() => handler);
        }));
        using var client = Client(factory, "Owner", Guid.NewGuid());
        var response = await client.PostAsJsonAsync(Url, Filters);
        response.StatusCode.Should().Be((HttpStatusCode)expected, await response.Content.ReadAsStringAsync());
        var text = await response.Content.ReadAsStringAsync();
        text.Should().NotContain("test-private-key").And.NotContain("PRIVATE PROVIDER ERROR");
        handler.Calls.Should().Be(1);
        if (expected == 200)
        {
            var result = (await response.Content.ReadFromJsonAsync<AiAnalysisDto>())!;
            result.Status.Should().Be("generated");
            result.Summary.Evidence.Single().Value.Should().Be(50000);
            result.Analytics.DataLimitations.Single().Code.Should().Be("EXCHANGES_EXCLUDED");
        }
    }

    [Fact]
    public async Task Analyze_Should_Return503WhenDisabledWithActiveData()
    {
        using var factory = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IAnalyticsService>();
            services.AddScoped<IAnalyticsService, FixedAnalytics>();
            services.Configure<AnalyticsAiOptions>(o => o.Enabled = false);
        }));
        using var client = Client(factory, "Owner", Guid.NewGuid());
        (await client.PostAsJsonAsync(Url, Filters)).StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
    }

    [Fact]
    public async Task Analyze_Should_RejectOversizedProviderInputWith422()
    {
        using var factory = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IAnalyticsService>();
            services.AddScoped<IAnalyticsService, OversizedAnalytics>();
            services.Configure<AnalyticsAiOptions>(o =>
            {
                o.Enabled = true; o.BaseUrl = "https://provider.example/v1"; o.Model = "test-model"; o.ApiKey = "test-key";
            });
        }));
        using var client = Client(factory, "Owner", Guid.NewGuid());
        var response = await client.PostAsJsonAsync(Url, Filters);
        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await response.Content.ReadAsStringAsync()).Should().Contain("periode lebih pendek");
    }

    private sealed class ProviderHandler(int status) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            request.RequestUri!.AbsoluteUri.Should().Be("https://provider.example/v1/chat/completions");
            if (status == 504) throw new TaskCanceledException();
            if (status == 502) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("not JSON") });
            if (status != 200) return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent("PRIVATE PROVIDER ERROR test-private-key") });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new
            {
                choices = new[] { new { finish_reason = "stop", message = new { content = JsonSerializer.Serialize(new {
                    summary = new { text = "Pendapatan tercatat pada periode ini.", evidencePaths = new[] { "current.metrics.netRevenue" } },
                    highlights = Array.Empty<object>(), recommendations = Array.Empty<object>() }) } } }
            }) });
        }
    }

    private sealed class FixedAnalytics : IAnalyticsService
    {
        public Task<AnalyticsSummaryDto> GetSummaryAsync(AnalyticsFilters filters, CancellationToken ct = default)
        {
            var period = new AnalyticsPeriodDto(filters.StartDate!.Value, filters.EndDate!.Value,
                new(50000, 0, 0, 50000, 1, 1, 20000, 30000, 60, 50000, 0, 0),
                Array.Empty<AnalyticsProductDto>(), Array.Empty<AnalyticsCategoryDto>(), Array.Empty<AnalyticsOutletDto>(), Array.Empty<AnalyticsNoticeDto>());
            return Task.FromResult(new AnalyticsSummaryDto(filters.OutletId, "IDR", "UTC", period, period,
                new(new(0, 0), new(0, 0), new(0, 0), new(0, 0), 0), new[] { new AnalyticsNoticeDto("EXCHANGES_EXCLUDED", "Exchange diabaikan.") }));
        }
    }

    private sealed class OversizedAnalytics : IAnalyticsService
    {
        public async Task<AnalyticsSummaryDto> GetSummaryAsync(AnalyticsFilters filters, CancellationToken ct = default) =>
            (await new FixedAnalytics().GetSummaryAsync(filters, ct)) with {
                DataLimitations = new[] { new AnalyticsNoticeDto("LARGE", new string('x', 70000)) } };
    }
}
