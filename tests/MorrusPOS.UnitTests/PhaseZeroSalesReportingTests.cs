using System.Globalization;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using MorrusPOS.Application.Features.Dashboard;
using MorrusPOS.Application.Features.Reports;
using MorrusPOS.Domain.Entities;
using MorrusPOS.Infrastructure.Persistence;
using MorrusPOS.Infrastructure.Services;

namespace MorrusPOS.UnitTests;

public class PhaseZeroSalesReportingTests : IDisposable
{
    private readonly AppDbContext _db = new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private static readonly DateTime January = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime February = January.AddMonths(1);

    [Theory]
    [InlineData(0, 30000)]
    [InlineData(1, 30000)]
    [InlineData(2, 30000)]
    [InlineData(1, 10001)]
    [InlineData(1, 0)]
    [InlineData(1, 150000)]
    public async Task Reports_Should_ReconcileMixedDiscountsAcrossProductsCategoriesAndRefunds(
        int returnedQty, int promotionalDiscount)
    {
        var outlet = new Outlet { Name = "Outlet A", Code = "A" };
        var food = new Category { Name = "Food" };
        var drink = new Category { Name = "Drink" };
        var meal = Product("Meal", food);
        var tea = Product("Tea", drink);
        var gift = Product("Gift", food);
        var sale = Sale(outlet, January.AddDays(9), TransactionChannel.Pos,
            Item(meal, 2, 50000, 20000, 10000), Item(tea, 1, 60000, 20000), Item(gift, 1, 0, 1000));
        sale.PromoDiscountTotal = promotionalDiscount * 2m / 3m;
        sale.VoucherDiscountTotal = promotionalDiscount / 3m;
        sale.DiscountTotal += promotionalDiscount;
        sale.GrandTotal -= promotionalDiscount;
        _db.Transactions.Add(sale);
        if (returnedQty > 0)
        {
            _db.Returns.Add(new Return
            {
                Transaction = sale, TransactionItem = sale.Items.First(), Qty = returnedQty,
                RefundMethod = "refund", ProcessedBy = Guid.NewGuid(), CreatedAt = February.AddDays(4)
            });
        }
        await _db.SaveChangesAsync();

        var reports = new ReportService(_db);
        var end = February.AddMonths(1).AddDays(-1);
        var recap = await reports.GetSalesRecapReportAsync(outlet.Id, January, end);
        var profit = await reports.GetProfitLossReportAsync(outlet.Id, January, end);
        var dashboard = await new DashboardService(_db).GetSummaryAsync(outlet.Id, January, end);
        var mealRevenue = 90000m - promotionalDiscount * 0.6m;
        var teaRevenue = 60000m - promotionalDiscount * 0.4m;
        var refund = mealRevenue * returnedQty / 2m;

        recap.GrossRevenue.Should().Be(160000);
        recap.TotalDiscount.Should().Be(10000 + promotionalDiscount);
        recap.TotalRefund.Should().Be(refund);
        recap.NetRevenue.Should().Be(150000 - promotionalDiscount - refund);
        recap.CostOfGoodsSold.Should().Be(61000 - 20000 * returnedQty);
        recap.TotalTax.Should().Be(11000);
        recap.TotalServiceCharge.Should().Be(5000);
        var mealLine = recap.ProductBreakdown.Single(line => line.ProductId == meal.Id);
        mealLine.TotalRevenue.Should().Be(mealRevenue - refund);
        mealLine.TotalQty.Should().Be(2 - returnedQty);
        recap.ProductBreakdown.Single(line => line.ProductId == tea.Id).TotalRevenue.Should().Be(teaRevenue);
        recap.ProductBreakdown.Single(line => line.ProductId == gift.Id).TotalRevenue.Should().Be(0);
        profit.CategoryBreakdown.Single(line => line.CategoryId == food.Id).Revenue.Should().Be(mealRevenue - refund);
        profit.CategoryBreakdown.Single(line => line.CategoryId == drink.Id).Revenue.Should().Be(teaRevenue);
        dashboard.TopCategories.Should().HaveCount(2);
        dashboard.TopCategories.Should().OnlyContain(category => category.TransactionCount == 1);
        dashboard.TopCategories.Single(category => category.CategoryId == food.Id)
            .TotalQtySold.Should().Be(3 - returnedQty);
        var foodCategory = dashboard.TopCategories.Single(category => category.CategoryId == food.Id);
        foodCategory.ContributionPercentage.Should().Be(recap.NetRevenue > 0
            ? Math.Round((mealRevenue - refund) / recap.NetRevenue * 100, 2) : 0);
        Reconcile(dashboard, recap, profit);

        // Taxes and service charges stay with the original sale; no invented refund amounts.
        var refundPeriod = await reports.GetSalesRecapReportAsync(outlet.Id, February, end);
        refundPeriod.TotalTax.Should().Be(0);
        refundPeriod.TotalServiceCharge.Should().Be(0);
        refundPeriod.NetRevenue.Should().Be(-refund);

        var exports = new[]
        {
            await reports.ExportSalesRecapExcelAsync(outlet.Id, January, end),
            await reports.ExportProfitLossExcelAsync(outlet.Id, January, end)
        };
        foreach (var export in exports)
        {
            using var stream = new MemoryStream(export.FileBytes);
            using var workbook = SpreadsheetDocument.Open(stream, false);
            var rows = workbook.WorkbookPart!.WorksheetParts.Single().Worksheet.Descendants<Row>()
                .Select(row => row.Elements<Cell>().Select(cell => cell.InnerText).ToArray())
                .Where(cells => cells.Length == 2).ToList();
            ExcelAmount(rows, "Total Pajak (Transaksi Asal, di Luar Pendapatan Bersih)").Should().Be(11000);
            ExcelAmount(rows, "Total Service Charge (Transaksi Asal, di Luar Pendapatan Bersih)").Should().Be(5000);
            ExcelAmount(rows, "Total Refund").Should().Be(refund);
            ExcelAmount(rows, "Pendapatan Bersih (Net Revenue)").Should().Be(recap.NetRevenue);
            ExcelAmount(rows, "Laba Kotor (Gross Profit)").Should().Be(recap.GrossProfit);
        }
    }

    [Fact]
    public async Task Dashboard_Should_ReconcileOutletsChannelsAndDailyTrendsAcrossRefundPeriods()
    {
        var outletA = new Outlet { Name = "Outlet A", Code = "A" };
        var outletB = new Outlet { Name = "Outlet B", Code = "B" };
        var product = Product("Meal", new Category { Name = "Food" });
        var saleA = Sale(outletA, January.AddDays(9), TransactionChannel.Pos, Item(product, 2, 50000, 30000));
        var saleB = Sale(outletB, February.AddDays(1), TransactionChannel.GoFood, Item(product, 1, 80000, 40000));
        _db.Transactions.AddRange(saleA, saleB);
        _db.Returns.Add(new Return
        {
            Transaction = saleA, TransactionItem = saleA.Items.Single(), Qty = 2,
            RefundMethod = "refund", ProcessedBy = Guid.NewGuid(), CreatedAt = February.AddDays(4)
        });
        saleA.Status = TransactionStatus.Refunded;
        // Excluded statuses have real items and fees, so accidental inclusion changes every aggregate.
        foreach (var status in new[] { TransactionStatus.Voided, TransactionStatus.Pending })
        {
            var excluded = Sale(outletB, February.AddDays(2), TransactionChannel.Pos, Item(product, 10, 90000, 40000));
            excluded.Status = status;
            _db.Transactions.Add(excluded);
        }
        await _db.SaveChangesAsync();

        var dashboards = new DashboardService(_db);
        var reports = new ReportService(_db);
        var end = February.AddMonths(1).AddDays(-1);
        var january = await dashboards.GetSummaryAsync(null, January, February.AddDays(-1));
        january.TotalSales.Should().Be(100000);
        january.TotalTransactions.Should().Be(1);
        var february = await dashboards.GetSummaryAsync(null, February, end);
        february.TotalSales.Should().Be(-20000);
        february.TotalTransactions.Should().Be(1);
        february.GrossProfit.Should().Be(0);
        february.SalesTrend.Single(day => day.Date == February.AddDays(1)).SalesAmount.Should().Be(80000);
        var refundDay = february.SalesTrend.Single(day => day.Date == February.AddDays(4));
        refundDay.SalesAmount.Should().Be(-100000);
        refundDay.TransactionCount.Should().Be(0);
        february.SalesChannels.Single(channel => channel.Channel == TransactionChannel.Pos).Amount.Should().Be(-100000);
        february.SalesChannels.Single(channel => channel.Channel == TransactionChannel.Pos).Count.Should().Be(0);
        february.SalesChannels.Single(channel => channel.Channel == TransactionChannel.GoFood).Amount.Should().Be(80000);
        february.OutletComparisons.Single(outlet => outlet.OutletId == outletA.Id).TotalSales.Should().Be(-100000);
        february.OutletComparisons.Single(outlet => outlet.OutletId == outletA.Id).TotalTransactions.Should().Be(0);
        february.OutletComparisons.Single(outlet => outlet.OutletId == outletB.Id).TotalSales.Should().Be(80000);

        foreach (var (start, finish) in new[] { (January, February.AddDays(-1)), (February, end), (January, end) })
        {
            var combined = await dashboards.GetSummaryAsync(null, start, finish);
            Reconcile(combined,
                await reports.GetSalesRecapReportAsync(null, start, finish),
                await reports.GetProfitLossReportAsync(null, start, finish));
            var filtered = new List<DashboardSummaryDto>();
            foreach (var outlet in new[] { outletA, outletB })
            {
                var scoped = await dashboards.GetSummaryAsync(outlet.Id, start, finish);
                Reconcile(scoped,
                    await reports.GetSalesRecapReportAsync(outlet.Id, start, finish),
                    await reports.GetProfitLossReportAsync(outlet.Id, start, finish));
                scoped.OutletComparisons.Should().BeEmpty();
                var comparison = combined.OutletComparisons.SingleOrDefault(row => row.OutletId == outlet.Id);
                (comparison?.TotalSales ?? 0).Should().Be(scoped.TotalSales);
                (comparison?.TotalTransactions ?? 0).Should().Be(scoped.TotalTransactions);
                filtered.Add(scoped);
            }
            filtered.Sum(row => row.TotalSales).Should().Be(combined.TotalSales);
            filtered.Sum(row => row.GrossProfit).Should().Be(combined.GrossProfit);
            combined.OutletComparisons.Sum(row => row.TotalSales).Should().Be(combined.TotalSales);
            combined.OutletComparisons.Sum(row => row.TotalTransactions).Should().Be(combined.TotalTransactions);
        }
    }

    private static void Reconcile(DashboardSummaryDto dashboard, SalesRecapReportDto recap, ProfitLossReportDto profit)
    {
        recap.NetRevenue.Should().Be(recap.GrossRevenue - recap.TotalDiscount - recap.TotalRefund);
        recap.GrossProfit.Should().Be(recap.NetRevenue - recap.CostOfGoodsSold);
        recap.ProductBreakdown.Sum(line => line.TotalRevenue).Should().Be(recap.NetRevenue);
        recap.ProductBreakdown.Sum(line => line.TotalCostOfGoodsSold).Should().Be(recap.CostOfGoodsSold);
        recap.ProductBreakdown.Sum(line => line.TotalGrossProfit).Should().Be(recap.GrossProfit);
        profit.NetRevenue.Should().Be(recap.NetRevenue);
        profit.CostOfGoodsSold.Should().Be(recap.CostOfGoodsSold);
        profit.GrossProfit.Should().Be(recap.GrossProfit);
        profit.TotalTax.Should().Be(recap.TotalTax);
        profit.TotalServiceCharge.Should().Be(recap.TotalServiceCharge);
        profit.CategoryBreakdown.Sum(line => line.Revenue).Should().Be(profit.NetRevenue);
        profit.CategoryBreakdown.Sum(line => line.CostOfGoodsSold).Should().Be(profit.CostOfGoodsSold);
        profit.CategoryBreakdown.Sum(line => line.GrossProfit).Should().Be(profit.GrossProfit);
        dashboard.TotalSales.Should().Be(recap.NetRevenue);
        dashboard.AverageOrderValue.Should().Be(dashboard.TotalTransactions > 0
            ? dashboard.TotalSales / dashboard.TotalTransactions : 0);
        dashboard.GrossProfit.Should().Be(recap.GrossProfit);
        dashboard.GrossMargin.Should().Be(dashboard.TotalSales > 0
            ? dashboard.GrossProfit / dashboard.TotalSales * 100 : 0);
        dashboard.SalesTrend.Sum(day => day.SalesAmount).Should().Be(dashboard.TotalSales);
        dashboard.SalesTrend.Sum(day => day.TransactionCount).Should().Be(dashboard.TotalTransactions);
        dashboard.SalesChannels.Sum(channel => channel.Amount).Should().Be(dashboard.TotalSales);
        dashboard.SalesChannels.Sum(channel => channel.Count).Should().Be(dashboard.TotalTransactions);
        // Fixtures have fewer than five products/categories, so top-five lists include the whole period.
        dashboard.TopProducts.Sum(line => line.TotalRevenue).Should().Be(dashboard.TotalSales);
        dashboard.TopCategories.Sum(line => line.TotalRevenue).Should().Be(dashboard.TotalSales);
    }

    [Fact]
    public async Task Reports_Should_ReturnZeroFeesAndEmptyBreakdowns_WhenPeriodIsEmpty()
    {
        var reports = new ReportService(_db);
        var recap = await reports.GetSalesRecapReportAsync(null, January, January);
        var profit = await reports.GetProfitLossReportAsync(null, January, January);
        var dashboard = await new DashboardService(_db).GetSummaryAsync(null, January, January);

        recap.TotalTax.Should().Be(0);
        recap.TotalServiceCharge.Should().Be(0);
        recap.NetRevenue.Should().Be(0);
        recap.ProductBreakdown.Should().BeEmpty();
        recap.PaymentBreakdown.Should().BeEmpty();
        dashboard.SalesTrend.Should().BeEmpty();
        dashboard.TopCategories.Should().BeEmpty();
        dashboard.OutletComparisons.Should().BeEmpty();
        Reconcile(dashboard, recap, profit);
    }

    private static decimal ExcelAmount(List<string[]> rows, string label) =>
        decimal.Parse(rows.Single(cells => cells[0] == label)[1], CultureInfo.InvariantCulture);

    private static Product Product(string name, Category category) =>
        new() { Name = name, Sku = name, Unit = "pcs", Category = category };

    private static TransactionItem Item(Product product, decimal qty, decimal price, decimal cost, decimal discount = 0) =>
        new() { Product = product, Qty = qty, UnitPrice = price, UnitCost = cost,
            DiscountAmount = discount, LineTotal = qty * price - discount };

    private static Transaction Sale(Outlet outlet, DateTime date, string channel, params TransactionItem[] items)
    {
        var subtotal = items.Sum(item => item.Qty * item.UnitPrice);
        var discount = items.Sum(item => item.DiscountAmount);
        return new Transaction
        {
            Outlet = outlet, UserId = Guid.NewGuid(), TransactionNumber = Guid.NewGuid().ToString(),
            Channel = channel, Status = TransactionStatus.Completed, CreatedAt = date, Items = items.ToList(),
            Subtotal = subtotal, ManualDiscountTotal = discount, DiscountTotal = discount,
            TaxTotal = 11000, ServiceChargeTotal = 5000, GrandTotal = subtotal - discount + 16000
        };
    }

    public void Dispose() => _db.Dispose();
}
