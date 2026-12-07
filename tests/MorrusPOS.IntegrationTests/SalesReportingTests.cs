using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MorrusPOS.Domain.Entities;
using MorrusPOS.Infrastructure.Persistence;
using MorrusPOS.Infrastructure.Services;

namespace MorrusPOS.IntegrationTests;

public class SalesReportingTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public SalesReportingTests(WebApplicationFactory<Program> factory) => _factory = factory;

    [Fact]
    public async Task Reports_Should_QueryPostgresAndKeepFeesSeparateFromGoodsRevenue()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        // Read existing data only: do not seed or change the developer's database.
        var originalSales = db.Transactions.AsNoTracking().Where(transaction =>
            transaction.Status == TransactionStatus.Completed || transaction.Status == TransactionStatus.Refunded);
        var date = (await originalSales.OrderByDescending(transaction => transaction.CreatedAt)
            .Select(transaction => (DateTime?)transaction.CreatedAt).FirstOrDefaultAsync()
            ?? new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)).Date;
        var end = date.AddDays(1);
        var headers = await originalSales.Where(transaction => transaction.CreatedAt >= date && transaction.CreatedAt < end)
            .Select(transaction => new { transaction.Subtotal, transaction.DiscountTotal,
                transaction.TaxTotal, transaction.ServiceChargeTotal }).ToListAsync();

        var reports = new ReportService(db);
        var recap = await reports.GetSalesRecapReportAsync(null, date, date);
        var profit = await reports.GetProfitLossReportAsync(null, date, date);
        var dashboard = await new DashboardService(db).GetSummaryAsync(null, date, date);

        recap.TotalTax.Should().Be(headers.Sum(transaction => transaction.TaxTotal));
        recap.TotalServiceCharge.Should().Be(headers.Sum(transaction => transaction.ServiceChargeTotal));
        recap.NetRevenue.Should().Be(headers.Sum(transaction => transaction.Subtotal - transaction.DiscountTotal) - recap.TotalRefund);
        profit.TotalTax.Should().Be(recap.TotalTax);
        profit.TotalServiceCharge.Should().Be(recap.TotalServiceCharge);
        profit.NetRevenue.Should().Be(recap.NetRevenue);
        profit.GrossProfit.Should().Be(recap.GrossProfit);
        dashboard.TotalSales.Should().Be(recap.NetRevenue);
        dashboard.GrossProfit.Should().Be(recap.GrossProfit);
        dashboard.TotalTransactions.Should().Be(headers.Count);
        dashboard.SalesTrend.Sum(day => day.SalesAmount).Should().Be(recap.NetRevenue);
        dashboard.SalesChannels.Sum(channel => channel.Amount).Should().Be(recap.NetRevenue);
        dashboard.OutletComparisons.Sum(outlet => outlet.TotalSales).Should().Be(recap.NetRevenue);
    }
}
