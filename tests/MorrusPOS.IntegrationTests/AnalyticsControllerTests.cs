using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MorrusPOS.Application.Common.Interfaces;
using MorrusPOS.Application.Features.Analytics;
using MorrusPOS.Domain.Entities;
using MorrusPOS.Infrastructure.Persistence;
using MorrusPOS.Infrastructure.Services;

namespace MorrusPOS.IntegrationTests;

public class AnalyticsControllerTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;
    private const string Url = "/api/analytics/summary?startDate=2026-02-01&endDate=2026-02-02";

    public AnalyticsControllerTests(WebApplicationFactory<Program> factory) => _factory = factory;

    private HttpClient Client(string? role = null, Guid? businessId = null)
    {
        var client = _factory.CreateClient();
        if (role != null)
        {
            using var scope = _factory.Services.CreateScope();
            var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
                jwt.GenerateAccessToken(Guid.NewGuid(), null, role, businessId, "Active", DateTime.UtcNow.AddYears(1)));
        }
        return client;
    }

    [Fact]
    public async Task Summary_Should_RequireAuthentication()
    {
        using var client = Client();
        (await client.GetAsync(Url)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("Kasir")]
    [InlineData("Keuangan")]
    [InlineData("Gudang")]
    [InlineData("KepalaCabang")]
    public async Task Summary_Should_ForbidOtherRoles(string role)
    {
        using var client = Client(role, Guid.NewGuid());
        (await client.GetAsync(Url)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData("Owner")]
    [InlineData("Admin")]
    public async Task Summary_Should_AllowPrivilegedRolesAndQueryPostgresWithinBusiness(string role)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        // Read existing data only; no developer accounts, sales, or tokens are inserted.
        var outlet = await db.Outlets.AsNoTracking().FirstOrDefaultAsync(row => row.BusinessId != null);
        outlet.Should().NotBeNull("the development database has seeded outlets");
        var date = (await db.Transactions.AsNoTracking().Where(row => row.OutletId == outlet!.Id
                && (row.Status == TransactionStatus.Completed || row.Status == TransactionStatus.Refunded))
            .OrderByDescending(row => row.CreatedAt).Select(row => (DateTime?)row.CreatedAt).FirstOrDefaultAsync()
            ?? new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc)).Date;
        var url = $"/api/analytics/summary?startDate={date:yyyy-MM-dd}&endDate={date:yyyy-MM-dd}";
        using var client = Client(role, outlet!.BusinessId);
        var response = await client.GetAsync(url + $"&outletId={outlet.Id}");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var summary = (await response.Content.ReadFromJsonAsync<AnalyticsSummaryDto>())!;
        var recap = await new ReportService(db).GetSalesRecapReportAsync(outlet.Id, date, date);
        summary.Current.Metrics.NetRevenue.Should().Be(recap.NetRevenue);
        summary.Current.Metrics.GrossProfit.Should().Be(recap.GrossProfit);
        summary.Current.Metrics.TotalTax.Should().Be(recap.TotalTax);
        summary.Current.Metrics.TotalServiceCharge.Should().Be(recap.TotalServiceCharge);
        summary.Current.Outlets.Should().OnlyContain(row => row.OutletId == outlet.Id);

        using var otherBusiness = Client(role, Guid.NewGuid());
        var rejected = await otherBusiness.GetAsync(url + $"&outletId={outlet.Id}");
        rejected.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var emptyResponse = await otherBusiness.GetAsync(url);
        emptyResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var empty = (await emptyResponse.Content.ReadFromJsonAsync<AnalyticsSummaryDto>())!;
        empty.Current.Metrics.NetRevenue.Should().Be(0);
        empty.Current.TopProducts.Should().BeEmpty();
        empty.Current.Outlets.Should().BeEmpty();
        empty.Previous.Outlets.Should().BeEmpty();
    }

    [Fact]
    public async Task Summary_Should_RejectMissingBusinessEvenForOwner()
    {
        using var client = Client("Owner");
        (await client.GetAsync(Url)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("")]
    [InlineData("?startDate=2026-02-01")]
    [InlineData("?startDate=invalid&endDate=2026-02-01")]
    [InlineData("?startDate=2026-02-02&endDate=2026-02-01")]
    [InlineData("?startDate=2025-01-01&endDate=2026-02-01")]
    public async Task Summary_Should_Return400ForInvalidPeriods(string query)
    {
        using var client = Client("Owner", Guid.NewGuid());
        (await client.GetAsync("/api/analytics/summary" + query)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}
