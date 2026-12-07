using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using MorrusPOS.Application.Common.Interfaces;
using MorrusPOS.Application.Features.Analytics;
using MorrusPOS.Domain.Entities;
using MorrusPOS.Infrastructure.Persistence;
using MorrusPOS.Infrastructure.Services;
using NSubstitute;

namespace MorrusPOS.UnitTests;

public class AnalyticsServiceTests : IDisposable
{
    private readonly AppDbContext _db;
    private readonly DbContextOptions<AppDbContext> _options = new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
    private readonly ICurrentUserService _user = Substitute.For<ICurrentUserService>();
    private readonly Guid _business = Guid.NewGuid();
    private static readonly DateTime Start = new(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc);

    public AnalyticsServiceTests()
    {
        // No EF tenant filter context: verifies the analytics loader's explicit business restriction too.
        _db = new AppDbContext(_options);
        _user.IsAuthenticated.Returns(true);
        _user.Role.Returns("Owner");
        _user.BusinessId.Returns(_business);
    }

    private Task<AnalyticsSummaryDto> Summary(Guid? outletId = null) =>
        new AnalyticsService(_db, _user).GetSummaryAsync(new(Start, Start.AddDays(1), outletId));

    [Fact]
    public async Task Summary_Should_ReconcileWithPhaseZeroAndExcludeOtherBusinessesAndPrivateData()
    {
        var a = Outlet("A", _business);
        var b = Outlet("B", _business);
        var foreign = Outlet("FOREIGN", Guid.NewGuid());
        var product = Product("Meal", _business);
        var second = Product("Tea", _business);
        var prior = Sale(a, product, Start.AddDays(-2), 2, 50000, 20000);
        prior.Status = TransactionStatus.Refunded;
        var current = Sale(a, product, Start, 2, 50000, 20000);
        current.ManualDiscountTotal = 10000;
        current.PromoDiscountTotal = 10000;
        current.VoucherDiscountTotal = 10000;
        current.DiscountTotal = 30000;
        current.Items.Single().DiscountAmount = 10000;
        current.Items.Single().LineTotal = 90000;
        current.GrandTotal -= 30000;
        var saleB = Sale(b, second, Start.AddDays(1).AddHours(23), 1, 60000, 20000);
        _db.Transactions.AddRange(prior, current, saleB,
            Sale(foreign, Product("FOREIGN_SECRET", foreign.BusinessId!.Value), Start, 10, 999999, 1000));
        _db.Returns.Add(new Return { Transaction = prior, TransactionItem = prior.Items.Single(), Qty = 2,
            RefundMethod = "refund", CreatedAt = Start.AddDays(1), ProcessedBy = Guid.NewGuid() });
        var foreignPrior = Sale(foreign, Product("FOREIGN_REFUND", foreign.BusinessId.Value), Start.AddDays(-1), 1, 999999, 1000);
        _db.Transactions.Add(foreignPrior);
        _db.Returns.Add(new Return { Transaction = foreignPrior, TransactionItem = foreignPrior.Items.Single(), Qty = 1,
            RefundMethod = "refund", CreatedAt = Start, ProcessedBy = Guid.NewGuid() });
        var excluded = Sale(a, product, Start, 20, 50000, 1000);
        excluded.Status = TransactionStatus.Voided;
        _db.Transactions.Add(excluded);
        await _db.SaveChangesAsync();

        var summary = await Summary();
        summary.Previous.StartDate.Should().Be(Start.AddDays(-2));
        summary.Previous.EndDate.Should().Be(Start.AddDays(-1));
        summary.Current.Metrics.NetRevenue.Should().Be(30000);
        summary.Current.Metrics.CostOfGoodsSold.Should().Be(20000);
        summary.Current.Metrics.GrossProfit.Should().Be(10000);
        summary.Current.Metrics.TotalTax.Should().Be(22000);
        summary.Current.Metrics.TotalServiceCharge.Should().Be(10000);
        summary.Current.Metrics.TransactionCount.Should().Be(2);
        summary.Current.Metrics.NetQty.Should().Be(1);
        summary.Previous.Metrics.NetRevenue.Should().Be(100000);
        summary.Comparison.NetRevenue.Difference.Should().Be(-70000);
        summary.Comparison.NetRevenue.PercentageChange.Should().Be(-70);
        summary.Comparison.TransactionCount.PercentageChange.Should().Be(100);
        summary.Comparison.GrossMarginPercentagePointChange.Should().BeApproximately(-26.6666666667m, 0.000001m);
        summary.Current.Outlets.Should().HaveCount(2);
        summary.Current.Outlets.Sum(outlet => outlet.NetRevenue).Should().Be(30000);
        summary.Current.Outlets.Sum(outlet => outlet.GrossProfit).Should().Be(10000);
        summary.Current.Categories.Sum(category => category.ContributionPercentage).Should().Be(100);
        summary.Currency.Should().Be("IDR");
        summary.TimeZone.Should().Be("UTC");
        summary.DataLimitations.Select(notice => notice.Code).Should().Contain(new[] {
            "PROPORTIONAL_DISCOUNT_ALLOCATION", "EXCHANGES_EXCLUDED", "REFUND_FEES_UNAVAILABLE" });

        foreach (var outlet in new[] { a, b })
        {
            var scoped = await Summary(outlet.Id);
            var reports = new ReportService(_db);
            var recap = await reports.GetSalesRecapReportAsync(outlet.Id, Start, Start.AddDays(1));
            var profit = await reports.GetProfitLossReportAsync(outlet.Id, Start, Start.AddDays(1));
            var dashboard = await new DashboardService(_db).GetSummaryAsync(outlet.Id, Start, Start.AddDays(1));
            scoped.Current.Metrics.NetRevenue.Should().Be(recap.NetRevenue).And.Be(dashboard.TotalSales);
            scoped.Current.Metrics.TotalRefund.Should().Be(recap.TotalRefund);
            scoped.Current.Metrics.CostOfGoodsSold.Should().Be(profit.CostOfGoodsSold);
            scoped.Current.Metrics.GrossProfit.Should().Be(profit.GrossProfit).And.Be(dashboard.GrossProfit);
            scoped.Current.TopProducts.Sum(row => row.NetRevenue).Should().Be(recap.NetRevenue);
            scoped.Current.Categories.Sum(row => row.NetRevenue).Should().Be(recap.NetRevenue);
            scoped.Current.Outlets.Single().OutletId.Should().Be(outlet.Id);
        }

        var json = JsonSerializer.Serialize(summary);
        foreach (var sensitive in new[] { "FOREIGN", "private-customer", "private-phone", "private-email", "private-token", "PasswordHash", "UserId", "CustomerId", "CustomerName", "RefreshToken" })
            json.Should().NotContain(sensitive);
    }

    [Theory]
    [InlineData("Owner")]
    [InlineData("Admin")]
    public async Task Summary_Should_AllowPrivilegedRolesAndReturnNullPercentagesForEmptyPeriods(string role)
    {
        _user.Role.Returns(role);
        var summary = await Summary();
        summary.Current.Metrics.NetRevenue.Should().Be(0);
        summary.Current.Metrics.GrossMarginPercentage.Should().BeNull();
        summary.Current.Metrics.AverageOrderValue.Should().BeNull();
        summary.Comparison.NetRevenue.PercentageChange.Should().BeNull();
        summary.Comparison.GrossMarginPercentagePointChange.Should().BeNull();
        summary.Current.Notices.Select(notice => notice.Code).Should().Contain("NO_ACTIVITY");
        summary.Current.Outlets.Should().BeEmpty();
    }

    [Theory]
    [InlineData("Kasir")]
    [InlineData("Keuangan")]
    [InlineData("Gudang")]
    [InlineData("KepalaCabang")]
    [InlineData(null)]
    public async Task Summary_Should_RejectOtherRoles(string? role)
    {
        _user.Role.Returns(role);
        var action = () => Summary();
        await action.Should().ThrowAsync<UnauthorizedAccessException>();
    }

    [Fact]
    public async Task Summary_Should_RejectAnonymousOrMissingBusinessContext()
    {
        _user.IsAuthenticated.Returns(false);
        var action = () => Summary();
        await action.Should().ThrowAsync<UnauthorizedAccessException>();
        _user.IsAuthenticated.Returns(true);
        _user.BusinessId.Returns((Guid?)null);
        await action.Should().ThrowAsync<UnauthorizedAccessException>();
        _user.BusinessId.Returns(Guid.Empty);
        await action.Should().ThrowAsync<UnauthorizedAccessException>();
    }

    [Fact]
    public async Task Summary_Should_RejectUnknownOrForeignOutletWithoutDisclosingItsExistence()
    {
        var outlet = Outlet("FOREIGN", Guid.NewGuid());
        _db.Outlets.Add(outlet);
        await _db.SaveChangesAsync();
        var foreignAction = () => Summary(outlet.Id);
        var missingAction = () => Summary(Guid.NewGuid());
        var foreign = await foreignAction.Should().ThrowAsync<InvalidOperationException>();
        var missing = await missingAction.Should().ThrowAsync<InvalidOperationException>();
        foreign.Which.Message.Should().Be(missing.Which.Message);
    }

    [Fact]
    public async Task Summary_Should_RejectMismatchedDbTenantContext()
    {
        var dbUser = Substitute.For<ICurrentUserService>();
        dbUser.BusinessId.Returns(Guid.NewGuid());
        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options, dbUser);
        var action = () => new AnalyticsService(db, _user).GetSummaryAsync(new(Start, Start, null));
        await action.Should().ThrowAsync<UnauthorizedAccessException>();
    }

    [Fact]
    public async Task Summary_Should_ValidateRequiredDatesRangeAndDateBounds()
    {
        var service = new AnalyticsService(_db, _user);
        foreach (var filters in new[] {
            new AnalyticsFilters(null, Start, null), new(Start, null, null),
            new(Start, Start.AddDays(-1), null), new(Start, Start.AddDays(366), null),
            new(DateTime.MinValue, DateTime.MinValue, null), new(DateTime.MaxValue, DateTime.MaxValue, null) })
        {
            var action = () => service.GetSummaryAsync(filters);
            await action.Should().ThrowAsync<InvalidOperationException>();
        }
        var leap = await service.GetSummaryAsync(new(new DateTime(2024, 1, 1), new DateTime(2024, 12, 31), null));
        (leap.Previous.EndDate - leap.Previous.StartDate).Days.Should().Be(365);
        var single = await service.GetSummaryAsync(new(Start.AddHours(12), Start.AddHours(23), null));
        single.Previous.StartDate.Should().Be(Start.AddDays(-1));
        single.Current.StartDate.Kind.Should().Be(DateTimeKind.Utc);
    }

    [Fact]
    public async Task Summary_Should_FlagRefundOnlyAndAvoidGrowthPercentagesAgainstNegativeBase()
    {
        var outlet = Outlet("A", _business);
        var sale = Sale(outlet, Product("Meal", _business), Start.AddDays(-5), 2, 50000, 20000);
        _db.Transactions.Add(sale);
        _db.Returns.Add(new Return { Transaction = sale, TransactionItem = sale.Items.Single(),
            Qty = 1, RefundMethod = "refund", CreatedAt = Start.AddDays(-1), ProcessedBy = Guid.NewGuid() });
        _db.Returns.Add(new Return { Transaction = sale, TransactionItem = sale.Items.Single(),
            Qty = 1, RefundMethod = "refund", CreatedAt = Start, ProcessedBy = Guid.NewGuid() });
        await _db.SaveChangesAsync();
        var summary = await Summary();
        summary.Current.Metrics.NetRevenue.Should().Be(-50000);
        summary.Current.Metrics.CostOfGoodsSold.Should().Be(-20000);
        summary.Current.Metrics.GrossMarginPercentage.Should().BeNull();
        summary.Current.Metrics.AverageOrderValue.Should().BeNull();
        summary.Current.Notices.Select(notice => notice.Code).Should().Contain("REFUND_ONLY");
        summary.Current.Categories.Single().ContributionPercentage.Should().BeNull();
        summary.Current.Outlets.Single().GrossMarginPercentage.Should().BeNull();
        summary.Comparison.NetRevenue.PercentageChange.Should().BeNull();
        summary.Comparison.GrossProfit.PercentageChange.Should().BeNull();
    }

    [Fact]
    public async Task Summary_Should_LimitTopProductsButKeepAllCategoriesAndOutlets()
    {
        for (var i = 1; i <= 7; i++)
            _db.Transactions.Add(Sale(Outlet($"Outlet {i}", _business), Product($"Product {i}", _business), Start, i, 10000, 5000));
        await _db.SaveChangesAsync();
        var period = (await Summary()).Current;
        period.TopProducts.Should().HaveCount(5);
        period.TopProducts.Select(row => row.NetQty).Should().Equal(7, 6, 5, 4, 3);
        period.Categories.Should().HaveCount(7);
        period.Outlets.Should().HaveCount(7);
        period.Outlets.Sum(row => row.NetRevenue).Should().Be(period.Metrics.NetRevenue);
    }

    [Fact]
    public async Task Summary_Should_FlagIncompletePeriodAndMissingItemRevenue()
    {
        var now = DateTime.UtcNow.Date;
        var sale = Sale(Outlet("A", _business), Product("Meal", _business), now, 1, 50000, 20000);
        sale.Subtotal = 60000;
        _db.Transactions.Add(sale);
        await _db.SaveChangesAsync();
        var summary = await new AnalyticsService(_db, _user).GetSummaryAsync(new(now, now, null));
        summary.Current.Notices.Select(notice => notice.Code).Should().Contain(new[] { "INCOMPLETE_PERIOD", "ITEM_RECONCILIATION_GAP" });
    }

    [Fact]
    public async Task Summary_Should_KeepBusinessesIsolatedWithActiveEfTenantFilters()
    {
        var otherBusiness = Guid.NewGuid();
        foreach (var (business, amount) in new[] { (_business, 50000m), (otherBusiness, 90000m) })
        {
            var outlet = Outlet(business.ToString(), business);
            var product = Product(business.ToString(), business);
            _db.Transactions.Add(Sale(outlet, product, Start, 1, amount, 10000));
            _db.Transactions.Add(Sale(outlet, product, Start.AddDays(-1), 1, amount / 2, 5000));
        }
        await _db.SaveChangesAsync();

        foreach (var (business, expected) in new[] { (_business, 50000m), (otherBusiness, 90000m) })
        {
            _user.BusinessId.Returns(business);
            using var scopedDb = new AppDbContext(_options, _user);
            var summary = await new AnalyticsService(scopedDb, _user).GetSummaryAsync(new(Start, Start.AddDays(1), null));
            var recap = await new ReportService(scopedDb).GetSalesRecapReportAsync(null, Start, Start.AddDays(1));
            var dashboard = await new DashboardService(scopedDb).GetSummaryAsync(null, Start, Start.AddDays(1));
            summary.Current.Metrics.NetRevenue.Should().Be(expected).And.Be(recap.NetRevenue).And.Be(dashboard.TotalSales);
            summary.Previous.Metrics.NetRevenue.Should().Be(expected / 2);
            summary.Current.Outlets.Should().ContainSingle().Which.OutletName.Should().Be(business.ToString());
            summary.Current.TopProducts.Should().ContainSingle().Which.ProductName.Should().Be(business.ToString());
            summary.Previous.Categories.Should().ContainSingle().Which.CategoryName.Should().Be(business.ToString());
        }
    }

    [Fact]
    public async Task Summary_Should_AssignSalesAndRefundsToExactAdjacentDateWindows()
    {
        var outlet = Outlet("A", _business);
        var product = Product("Meal", _business);
        var oldSale = Sale(outlet, product, Start.AddDays(-3), 2, 1000, 500);
        _db.Transactions.AddRange(oldSale,
            Sale(outlet, product, Start.AddDays(-2), 1, 10000, 5000),
            Sale(outlet, product, Start.AddTicks(-1), 1, 20000, 10000),
            Sale(outlet, product, Start, 1, 30000, 15000),
            Sale(outlet, product, Start.AddDays(2).AddTicks(-1), 1, 40000, 20000),
            Sale(outlet, product, Start.AddDays(2), 1, 50000, 25000));
        foreach (var date in new[] { Start.AddTicks(-1), Start })
            _db.Returns.Add(new Return { Transaction = oldSale, TransactionItem = oldSale.Items.Single(),
                Qty = 1, RefundMethod = "refund", CreatedAt = date, ProcessedBy = Guid.NewGuid() });
        await _db.SaveChangesAsync();

        var summary = await Summary();
        summary.Previous.Metrics.GrossRevenue.Should().Be(30000);
        summary.Current.Metrics.GrossRevenue.Should().Be(70000);
        summary.Previous.Metrics.TotalRefund.Should().Be(1000);
        summary.Current.Metrics.TotalRefund.Should().Be(1000);
        summary.Previous.Metrics.NetRevenue.Should().Be(29000);
        summary.Current.Metrics.NetRevenue.Should().Be(69000);
        summary.Current.Metrics.TransactionCount.Should().Be(2);
        summary.Previous.Metrics.TransactionCount.Should().Be(2);
    }

    private static Outlet Outlet(string name, Guid businessId) => new() { Name = name, Code = name, BusinessId = businessId };
    private static Product Product(string name, Guid businessId) => new()
    {
        Name = name, Sku = name, Unit = "pcs", BusinessId = businessId,
        Category = new Category { Name = name, BusinessId = businessId }
    };
    private static Transaction Sale(Outlet outlet, Product product, DateTime date, decimal qty, decimal price, decimal cost) => new()
    {
        Outlet = outlet, UserId = Guid.NewGuid(), TransactionNumber = Guid.NewGuid().ToString(),
        CreatedAt = date, Status = TransactionStatus.Completed, Subtotal = qty * price,
        TaxTotal = 11000, ServiceChargeTotal = 5000, GrandTotal = qty * price + 16000,
        CustomerNameSnapshot = "private-customer", CustomerPhoneSnapshot = "private-phone",
        Customer = new Customer { CustomerCode = Guid.NewGuid().ToString(), BusinessId = outlet.BusinessId,
            Name = "private-customer", Email = "private-email", Phone = "private-phone" },
        Items = new List<TransactionItem> { new() { Product = product, Qty = qty, UnitPrice = price,
            UnitCost = cost, LineTotal = qty * price } }
    };

    public void Dispose() => _db.Dispose();
}
