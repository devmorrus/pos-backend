using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using MorrusPOS.Application.Features.Dashboard;
using MorrusPOS.Application.Features.Reports;
using MorrusPOS.Domain.Entities;
using MorrusPOS.Infrastructure.Persistence;
using MorrusPOS.Infrastructure.Services;
using Xunit;

namespace MorrusPOS.UnitTests;

public class DashboardAndReportServiceTests : IDisposable
{
    private readonly AppDbContext _dbContext;

    public DashboardAndReportServiceTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        _dbContext = new AppDbContext(options);
    }

    public void Dispose()
    {
        _dbContext.Database.EnsureDeleted();
        _dbContext.Dispose();
    }

    [Fact]
    public async Task GetSummaryAsync_Should_CalculateCorrectAggregates()
    {
        // Arrange
        var outletId = Guid.NewGuid();
        var outlet = new Outlet { Id = outletId, Code = "OUT-1", Name = "Outlet 1", IsActive = true };
        _dbContext.Outlets.Add(outlet);

        var category = new Category { Id = Guid.NewGuid(), Name = "Makanan" };
        _dbContext.Categories.Add(category);

        var product = new Product
        {
            Id = Guid.NewGuid(),
            CategoryId = category.Id,
            Sku = "SKU-001",
            Name = "Beras 5kg",
            BasePrice = 60000,
            CostPrice = 50000,
            Unit = "pcs",
            IsActive = true
        };
        _dbContext.Products.Add(product);

        var trxId = Guid.NewGuid();
        var transaction = new Transaction
        {
            Id = trxId,
            OutletId = outletId,
            UserId = Guid.NewGuid(),
            TransactionNumber = "TRX-1",
            Channel = TransactionChannel.Pos,
            Status = TransactionStatus.Completed,
            Subtotal = 60000,
            DiscountTotal = 5000,
            TaxTotal = 0,
            GrandTotal = 55000,
            CreatedAt = DateTime.UtcNow
        };
        _dbContext.Transactions.Add(transaction);

        var item = new TransactionItem
        {
            Id = Guid.NewGuid(),
            TransactionId = trxId,
            ProductId = product.Id,
            Qty = 1,
            UnitPrice = 60000,
            UnitCost = 50000,
            DiscountAmount = 5000,
            LineTotal = 55000
        };
        _dbContext.TransactionItems.Add(item);

        var payment = new Payment
        {
            Id = Guid.NewGuid(),
            TransactionId = trxId,
            Method = PaymentMethod.Cash,
            Amount = 55000
        };
        _dbContext.Payments.Add(payment);

        await _dbContext.SaveChangesAsync();

        var service = new DashboardService(_dbContext);

        // Act
        var result = await service.GetSummaryAsync(outletId, DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(1));

        // Assert
        result.TotalSales.Should().Be(55000);
        result.TotalTransactions.Should().Be(1);
        result.AverageOrderValue.Should().Be(55000);
        result.GrossProfit.Should().Be(5000); // 55000 (GrandTotal) - 50000 (HPP)
        ((double)result.GrossMargin).Should().BeApproximately(9.09, 0.01);
        result.SalesTrend.Should().HaveCount(1);
        result.PaymentMethods.Should().HaveCount(1);
        result.PaymentMethods[0].Method.Should().Be("cash");
        result.PaymentMethods[0].Amount.Should().Be(55000);
        result.TopProducts.Should().HaveCount(1);
        result.TopProducts[0].ProductName.Should().Be("Beras 5kg");
        result.TopProducts[0].QtySold.Should().Be(1);
    }

    [Fact]
    public async Task GetProfitLossReportAsync_Should_CalculateCorrectProfitLoss()
    {
        // Arrange
        var outletId = Guid.NewGuid();
        var outlet = new Outlet { Id = outletId, Code = "OUT-1", Name = "Outlet 1", IsActive = true };
        _dbContext.Outlets.Add(outlet);

        var category = new Category { Id = Guid.NewGuid(), Name = "Sembako" };
        _dbContext.Categories.Add(category);

        var product = new Product
        {
            Id = Guid.NewGuid(),
            CategoryId = category.Id,
            Sku = "SKU-003",
            Name = "Beras 5kg",
            BasePrice = 65000,
            CostPrice = 50000,
            Unit = "pcs",
            IsActive = true
        };
        _dbContext.Products.Add(product);

        var trxId = Guid.NewGuid();
        var transaction = new Transaction
        {
            Id = trxId,
            OutletId = outletId,
            UserId = Guid.NewGuid(),
            TransactionNumber = "TRX-2",
            Channel = TransactionChannel.Pos,
            Status = TransactionStatus.Completed,
            Subtotal = 65000,
            DiscountTotal = 0,
            TaxTotal = 0,
            GrandTotal = 65000,
            CreatedAt = DateTime.UtcNow
        };
        _dbContext.Transactions.Add(transaction);

        var item = new TransactionItem
        {
            Id = Guid.NewGuid(),
            TransactionId = trxId,
            ProductId = product.Id,
            Qty = 1,
            UnitPrice = 65000,
            UnitCost = 50000,
            DiscountAmount = 0,
            LineTotal = 65000
        };
        _dbContext.TransactionItems.Add(item);

        await _dbContext.SaveChangesAsync();

        var service = new ReportService(_dbContext);

        // Act
        var report = await service.GetProfitLossReportAsync(outletId, DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(1));
        var export = await service.ExportProfitLossExcelAsync(outletId, DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(1));

        // Assert
        report.GrossRevenue.Should().Be(65000);
        report.CostOfGoodsSold.Should().Be(50000);
        report.GrossProfit.Should().Be(15000);
        report.CategoryBreakdown.Should().HaveCount(1);
        report.CategoryBreakdown[0].CategoryName.Should().Be("Sembako");
        report.CategoryBreakdown[0].GrossProfit.Should().Be(15000);

        export.FileBytes.Should().NotBeNull();
        export.ContentType.Should().Be("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        export.FileName.Should().Contain("Laporan_Laba_Rugi");
    }

    [Fact]
    public async Task GetPurchaseRecapReportAsync_Should_CalculateCorrectPurchases()
    {
        // Arrange
        var supplierId = Guid.NewGuid();
        var supplier = new Supplier { Id = supplierId, Name = "Supplier Utama", ContactPerson = "Budi" };
        _dbContext.Suppliers.Add(supplier);

        var outletId = Guid.NewGuid();
        var outlet = new Outlet { Id = outletId, Code = "OUT-1", Name = "Outlet Utama", IsActive = true };
        _dbContext.Outlets.Add(outlet);

        var category = new Category { Id = Guid.NewGuid(), Name = "Sembako" };
        _dbContext.Categories.Add(category);

        var product = new Product
        {
            Id = Guid.NewGuid(),
            CategoryId = category.Id,
            Sku = "SKU-999",
            Name = "Minyak Goreng 1L",
            BasePrice = 20000,
            CostPrice = 15000,
            Unit = "pcs",
            IsActive = true
        };
        _dbContext.Products.Add(product);

        var poId = Guid.NewGuid();
        var po = new PurchaseOrder
        {
            Id = poId,
            SupplierId = supplierId,
            OutletId = outletId,
            PoNumber = "PO-2026-001",
            PoDate = DateTime.UtcNow,
            Status = "completed",
            TotalAmount = 75000,
            CreatedBy = Guid.NewGuid(),
            CreatedAt = DateTime.UtcNow
        };
        _dbContext.PurchaseOrders.Add(po);

        var poItem = new PurchaseOrderItem
        {
            Id = Guid.NewGuid(),
            PurchaseOrderId = poId,
            ProductId = product.Id,
            Qty = 5,
            UnitCost = 15000
        };
        _dbContext.PurchaseOrderItems.Add(poItem);

        await _dbContext.SaveChangesAsync();

        var service = new ReportService(_dbContext);

        // Act
        var report = await service.GetPurchaseRecapReportAsync(outletId, DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(1));
        var export = await service.ExportPurchaseRecapExcelAsync(outletId, DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(1));

        // Assert
        report.TotalSpent.Should().Be(75000);
        report.TotalOrdersCount.Should().Be(1);
        report.ProductBreakdown.Should().HaveCount(1);
        report.ProductBreakdown[0].ProductName.Should().Be("Minyak Goreng 1L");
        report.ProductBreakdown[0].TotalQty.Should().Be(5);
        report.ProductBreakdown[0].AverageUnitCost.Should().Be(15000);
        report.ProductBreakdown[0].TotalSpent.Should().Be(75000);

        report.SupplierBreakdown.Should().HaveCount(1);
        report.SupplierBreakdown[0].SupplierName.Should().Be("Supplier Utama");
        report.SupplierBreakdown[0].TotalOrders.Should().Be(1);
        report.SupplierBreakdown[0].TotalSpent.Should().Be(75000);

        export.FileBytes.Should().NotBeNull();
        export.ContentType.Should().Be("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        export.FileName.Should().Contain("Rekap_Pembelian");
    }

    [Fact]
    public async Task GetSalesRecapReportAsync_Should_CalculateCorrectSales()
    {
        // Arrange
        var outletId = Guid.NewGuid();
        var outlet = new Outlet { Id = outletId, Code = "OUT-1", Name = "Outlet Utama", IsActive = true };
        _dbContext.Outlets.Add(outlet);

        var category = new Category { Id = Guid.NewGuid(), Name = "Minuman" };
        _dbContext.Categories.Add(category);

        var product = new Product
        {
            Id = Guid.NewGuid(),
            CategoryId = category.Id,
            Sku = "SKU-888",
            Name = "Teh Manis",
            BasePrice = 5000,
            CostPrice = 3000,
            Unit = "pcs",
            IsActive = true
        };
        _dbContext.Products.Add(product);

        var trxId = Guid.NewGuid();
        var transaction = new Transaction
        {
            Id = trxId,
            OutletId = outletId,
            UserId = Guid.NewGuid(),
            TransactionNumber = "TRX-SALES-RECAP",
            Channel = TransactionChannel.Pos,
            Status = TransactionStatus.Completed,
            Subtotal = 10000,
            DiscountTotal = 1000,
            TaxTotal = 0,
            GrandTotal = 9000,
            CreatedAt = DateTime.UtcNow
        };
        _dbContext.Transactions.Add(transaction);

        var item = new TransactionItem
        {
            Id = Guid.NewGuid(),
            TransactionId = trxId,
            ProductId = product.Id,
            Qty = 2,
            UnitPrice = 5000,
            UnitCost = 3000,
            DiscountAmount = 1000,
            LineTotal = 9000
        };
        _dbContext.TransactionItems.Add(item);

        var payment = new Payment
        {
            Id = Guid.NewGuid(),
            TransactionId = trxId,
            Method = "qris",
            Amount = 9000
        };
        _dbContext.Payments.Add(payment);

        await _dbContext.SaveChangesAsync();

        var service = new ReportService(_dbContext);

        // Act
        var report = await service.GetSalesRecapReportAsync(outletId, DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(1));
        var export = await service.ExportSalesRecapExcelAsync(outletId, DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(1));

        // Assert
        report.GrossRevenue.Should().Be(10000);
        report.TotalDiscount.Should().Be(1000);
        report.NetRevenue.Should().Be(9000);
        report.CostOfGoodsSold.Should().Be(6000); // 2 * 3000
        report.GrossProfit.Should().Be(3000); // 9000 - 6000

        report.ProductBreakdown.Should().HaveCount(1);
        report.ProductBreakdown[0].ProductName.Should().Be("Teh Manis");
        report.ProductBreakdown[0].TotalQty.Should().Be(2);
        report.ProductBreakdown[0].TotalRevenue.Should().Be(9000);
        report.ProductBreakdown[0].TotalCostOfGoodsSold.Should().Be(6000);
        report.ProductBreakdown[0].TotalGrossProfit.Should().Be(3000);

        report.PaymentBreakdown.Should().HaveCount(1);
        report.PaymentBreakdown[0].PaymentMethod.Should().Be("qris");
        report.PaymentBreakdown[0].TransactionCount.Should().Be(1);
        report.PaymentBreakdown[0].TotalCollected.Should().Be(9000);

        export.FileBytes.Should().NotBeNull();
        export.ContentType.Should().Be("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        export.FileName.Should().Contain("Rekap_Penjualan");
    }

    [Fact]
    public async Task SalesReports_Should_ExcludeTaxAndDeductRefunds()
    {
        // Arrange
        var outletId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var transactionId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var saleDate = new DateTime(2026, 1, 10, 9, 0, 0, DateTimeKind.Utc);
        var refundDate = new DateTime(2026, 1, 15, 10, 0, 0, DateTimeKind.Utc);

        _dbContext.Outlets.Add(new Outlet { Id = outletId, Code = "OUT-1", Name = "Outlet 1", IsActive = true });
        _dbContext.Categories.Add(new Category { Id = categoryId, Name = "Makanan" });
        _dbContext.Products.Add(new Product
        {
            Id = productId,
            CategoryId = categoryId,
            Sku = "SKU-REFUND",
            Name = "Nasi Goreng",
            BasePrice = 50000,
            CostPrice = 30000,
            Unit = "pcs",
            IsActive = true
        });

        _dbContext.Transactions.Add(new Transaction
        {
            Id = transactionId,
            OutletId = outletId,
            UserId = Guid.NewGuid(),
            TransactionNumber = "TRX-REFUND",
            Channel = TransactionChannel.Pos,
            Status = TransactionStatus.Completed,
            Subtotal = 100000,
            DiscountTotal = 10000,
            PromoDiscountTotal = 10000,
            ServiceChargeTotal = 5000,
            TaxTotal = 11000,
            GrandTotal = 106000,
            CreatedAt = saleDate
        });

        _dbContext.TransactionItems.Add(new TransactionItem
        {
            Id = itemId,
            TransactionId = transactionId,
            ProductId = productId,
            Qty = 2,
            UnitPrice = 50000,
            UnitCost = 30000,
            DiscountAmount = 0,
            LineTotal = 100000
        });

        _dbContext.Payments.Add(new Payment
        {
            Id = Guid.NewGuid(),
            TransactionId = transactionId,
            Method = PaymentMethod.Cash,
            Amount = 106000
        });

        _dbContext.Returns.Add(new Return
        {
            Id = Guid.NewGuid(),
            TransactionId = transactionId,
            TransactionItemId = itemId,
            Qty = 1,
            RefundMethod = "refund",
            ProcessedBy = Guid.NewGuid(),
            CreatedAt = refundDate
        });

        // Exchange is intentionally ignored until the replacement item is recorded.
        _dbContext.Returns.Add(new Return
        {
            Id = Guid.NewGuid(),
            TransactionId = transactionId,
            TransactionItemId = itemId,
            Qty = 1,
            RefundMethod = "exchange",
            ProcessedBy = Guid.NewGuid(),
            CreatedAt = refundDate
        });

        await _dbContext.SaveChangesAsync();

        var dashboardService = new DashboardService(_dbContext);
        var reportService = new ReportService(_dbContext);
        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var end = new DateTime(2026, 1, 31, 0, 0, 0, DateTimeKind.Utc);

        // Act
        var dashboard = await dashboardService.GetSummaryAsync(outletId, start, end);
        var salesRecap = await reportService.GetSalesRecapReportAsync(outletId, start, end);
        var profitLoss = await reportService.GetProfitLossReportAsync(outletId, start, end);

        // Assert - dashboard excludes tax and service charge, refund is deducted
        dashboard.TotalSales.Should().Be(45000);
        dashboard.TotalTransactions.Should().Be(1);
        dashboard.AverageOrderValue.Should().Be(45000);
        dashboard.GrossProfit.Should().Be(15000);
        ((double)dashboard.GrossMargin).Should().BeApproximately(33.33, 0.01);
        dashboard.PaymentMethods.Single().Amount.Should().Be(106000);
        dashboard.SalesChannels.Single().Amount.Should().Be(45000);
        dashboard.TopProducts.Single().QtySold.Should().Be(1);
        dashboard.TopProducts.Single().TotalRevenue.Should().Be(45000);
        dashboard.TopCategories.Single().TotalRevenue.Should().Be(45000);
        dashboard.TopCategories.Single().TotalQtySold.Should().Be(1);
        dashboard.TopCategories.Single().TransactionCount.Should().Be(1);
        dashboard.TopCategories.Single().ContributionPercentage.Should().Be(100);

        // Assert - sales recap deducts the refund and allocates the promo discount
        salesRecap.GrossRevenue.Should().Be(100000);
        salesRecap.TotalDiscount.Should().Be(10000);
        salesRecap.TotalRefund.Should().Be(45000);
        salesRecap.NetRevenue.Should().Be(45000);
        salesRecap.CostOfGoodsSold.Should().Be(30000);
        salesRecap.GrossProfit.Should().Be(15000);
        salesRecap.ProductBreakdown.Single().TotalQty.Should().Be(1);
        salesRecap.ProductBreakdown.Single().TotalRevenue.Should().Be(45000);
        salesRecap.ProductBreakdown.Single().TotalCostOfGoodsSold.Should().Be(30000);
        salesRecap.ProductBreakdown.Single().TotalGrossProfit.Should().Be(15000);

        // Assert - profit/loss uses pre-tax revenue and deducts the refund
        profitLoss.GrossRevenue.Should().Be(100000);
        profitLoss.TotalDiscount.Should().Be(10000);
        profitLoss.TotalTax.Should().Be(11000);
        profitLoss.TotalRefund.Should().Be(45000);
        profitLoss.NetRevenue.Should().Be(45000);
        profitLoss.CostOfGoodsSold.Should().Be(30000);
        profitLoss.GrossProfit.Should().Be(15000);
        profitLoss.CategoryBreakdown.Single().Revenue.Should().Be(45000);
        profitLoss.CategoryBreakdown.Single().CostOfGoodsSold.Should().Be(30000);
        profitLoss.CategoryBreakdown.Single().GrossProfit.Should().Be(15000);
    }

    [Fact]
    public async Task SalesReports_Should_AttributeRefundToReturnPeriod()
    {
        // Arrange
        var outletId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var transactionId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var saleDate = new DateTime(2026, 1, 10, 9, 0, 0, DateTimeKind.Utc);
        var refundDate = new DateTime(2026, 2, 5, 10, 0, 0, DateTimeKind.Utc);

        _dbContext.Outlets.Add(new Outlet { Id = outletId, Code = "OUT-1", Name = "Outlet 1", IsActive = true });
        _dbContext.Categories.Add(new Category { Id = categoryId, Name = "Minuman" });
        _dbContext.Products.Add(new Product
        {
            Id = productId,
            CategoryId = categoryId,
            Sku = "SKU-PERIOD",
            Name = "Es Teh",
            BasePrice = 50000,
            CostPrice = 30000,
            Unit = "pcs",
            IsActive = true
        });

        _dbContext.Transactions.Add(new Transaction
        {
            Id = transactionId,
            OutletId = outletId,
            UserId = Guid.NewGuid(),
            TransactionNumber = "TRX-PERIOD",
            Channel = TransactionChannel.Pos,
            Status = TransactionStatus.Completed,
            Subtotal = 100000,
            DiscountTotal = 10000,
            PromoDiscountTotal = 10000,
            GrandTotal = 90000,
            CreatedAt = saleDate
        });

        _dbContext.TransactionItems.Add(new TransactionItem
        {
            Id = itemId,
            TransactionId = transactionId,
            ProductId = productId,
            Qty = 2,
            UnitPrice = 50000,
            UnitCost = 30000,
            DiscountAmount = 0,
            LineTotal = 100000
        });

        _dbContext.Returns.Add(new Return
        {
            Id = Guid.NewGuid(),
            TransactionId = transactionId,
            TransactionItemId = itemId,
            Qty = 1,
            RefundMethod = "refund",
            ProcessedBy = Guid.NewGuid(),
            CreatedAt = refundDate
        });

        await _dbContext.SaveChangesAsync();

        var dashboardService = new DashboardService(_dbContext);
        var reportService = new ReportService(_dbContext);
        var januaryStart = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var januaryEnd = new DateTime(2026, 1, 31, 0, 0, 0, DateTimeKind.Utc);
        var februaryStart = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc);
        var februaryEnd = new DateTime(2026, 2, 28, 0, 0, 0, DateTimeKind.Utc);

        // Act
        var januaryRecap = await reportService.GetSalesRecapReportAsync(outletId, januaryStart, januaryEnd);
        var februaryRecap = await reportService.GetSalesRecapReportAsync(outletId, februaryStart, februaryEnd);
        var februaryDashboard = await dashboardService.GetSummaryAsync(outletId, februaryStart, februaryEnd);

        // Assert - January keeps the original sale
        januaryRecap.NetRevenue.Should().Be(90000);
        januaryRecap.TotalRefund.Should().Be(0);
        januaryRecap.CostOfGoodsSold.Should().Be(60000);
        januaryRecap.ProductBreakdown.Single().TotalQty.Should().Be(2);

        // Assert - February records the refund, even though the sale happened in January
        februaryRecap.GrossRevenue.Should().Be(0);
        februaryRecap.TotalRefund.Should().Be(45000);
        februaryRecap.NetRevenue.Should().Be(-45000);
        februaryRecap.CostOfGoodsSold.Should().Be(-30000);
        februaryRecap.GrossProfit.Should().Be(-15000);
        februaryRecap.ProductBreakdown.Single().TotalQty.Should().Be(-1);
        februaryRecap.ProductBreakdown.Single().TotalRevenue.Should().Be(-45000);
        februaryDashboard.TotalSales.Should().Be(-45000);
        februaryDashboard.TotalTransactions.Should().Be(0);
        februaryDashboard.AverageOrderValue.Should().Be(0);
        februaryDashboard.GrossProfit.Should().Be(-15000);
        februaryDashboard.GrossMargin.Should().Be(0);
        februaryDashboard.TopProducts.Single().QtySold.Should().Be(-1);
    }

    [Fact]
    public async Task Dashboard_Should_IncludeFullyRefundedSaleWithoutDoubleCounting()
    {
        // Arrange
        var outletId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var transactionId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var saleDate = new DateTime(2026, 3, 10, 9, 0, 0, DateTimeKind.Utc);

        _dbContext.Outlets.Add(new Outlet { Id = outletId, Code = "OUT-1", Name = "Outlet 1", IsActive = true });
        _dbContext.Categories.Add(new Category { Id = categoryId, Name = "Snack" });
        _dbContext.Products.Add(new Product
        {
            Id = productId,
            CategoryId = categoryId,
            Sku = "SKU-FULL-REFUND",
            Name = "Keripik",
            BasePrice = 10000,
            CostPrice = 6000,
            Unit = "pcs",
            IsActive = true
        });

        _dbContext.Transactions.Add(new Transaction
        {
            Id = transactionId,
            OutletId = outletId,
            UserId = Guid.NewGuid(),
            TransactionNumber = "TRX-FULL-REFUND",
            Channel = TransactionChannel.Pos,
            Status = TransactionStatus.Refunded,
            Subtotal = 10000,
            DiscountTotal = 1000,
            PromoDiscountTotal = 1000,
            GrandTotal = 9000,
            CreatedAt = saleDate
        });

        _dbContext.TransactionItems.Add(new TransactionItem
        {
            Id = itemId,
            TransactionId = transactionId,
            ProductId = productId,
            Qty = 1,
            UnitPrice = 10000,
            UnitCost = 6000,
            DiscountAmount = 0,
            LineTotal = 10000
        });

        _dbContext.Returns.Add(new Return
        {
            Id = Guid.NewGuid(),
            TransactionId = transactionId,
            TransactionItemId = itemId,
            Qty = 1,
            RefundMethod = "refund",
            ProcessedBy = Guid.NewGuid(),
            CreatedAt = saleDate.AddHours(1)
        });

        // Voided sales must not be counted at all.
        _dbContext.Transactions.Add(new Transaction
        {
            Id = Guid.NewGuid(),
            OutletId = outletId,
            UserId = Guid.NewGuid(),
            TransactionNumber = "TRX-VOIDED",
            Channel = TransactionChannel.Pos,
            Status = TransactionStatus.Voided,
            Subtotal = 50000,
            DiscountTotal = 0,
            GrandTotal = 50000,
            CreatedAt = saleDate
        });

        await _dbContext.SaveChangesAsync();

        var dashboardService = new DashboardService(_dbContext);
        var reportService = new ReportService(_dbContext);
        var start = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        var end = new DateTime(2026, 3, 31, 0, 0, 0, DateTimeKind.Utc);

        // Act
        var dashboard = await dashboardService.GetSummaryAsync(outletId, start, end);
        var salesRecap = await reportService.GetSalesRecapReportAsync(outletId, start, end);

        // Assert
        dashboard.TotalSales.Should().Be(0);
        dashboard.TotalTransactions.Should().Be(1);
        dashboard.GrossProfit.Should().Be(0);
        dashboard.GrossMargin.Should().Be(0);
        dashboard.TopProducts.Single().QtySold.Should().Be(0);
        dashboard.TopProducts.Single().TotalRevenue.Should().Be(0);

        salesRecap.NetRevenue.Should().Be(0);
        salesRecap.TotalRefund.Should().Be(9000);
        salesRecap.CostOfGoodsSold.Should().Be(0);
        salesRecap.GrossProfit.Should().Be(0);
        salesRecap.ProductBreakdown.Single().TotalQty.Should().Be(0);
        salesRecap.ProductBreakdown.Single().TotalRevenue.Should().Be(0);
    }
}
