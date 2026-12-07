using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MorrusPOS.Application.Features.Dashboard;
using MorrusPOS.Domain.Entities;
using MorrusPOS.Infrastructure.Persistence;

namespace MorrusPOS.Infrastructure.Services;

public class DashboardService : IDashboardService
{
    private readonly AppDbContext _dbContext;

    public DashboardService(AppDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<DashboardSummaryDto> GetSummaryAsync(
        Guid? outletId, 
        DateTime startDate, 
        DateTime endDate, 
        CancellationToken ct = default)
    {
        var startUtc = DateTime.SpecifyKind(startDate.Date, DateTimeKind.Utc);
        var endUtc = DateTime.SpecifyKind(endDate.Date.AddDays(1).AddTicks(-1), DateTimeKind.Utc);

        var snapshot = await SalesPeriodLoader.LoadAsync(_dbContext, outletId, startUtc, endUtc, ct);

        // Net sales exclude tax and service charge; refunds in this period are deducted.
        var totalSales = snapshot.NetRevenue;
        var totalTransactions = snapshot.Transactions.Count;
        var avgOrderValue = totalTransactions > 0 ? totalSales / totalTransactions : 0;
        var grossProfit = snapshot.GrossProfit;
        var grossMargin = totalSales > 0 ? (grossProfit / totalSales) * 100 : 0;

        // 3. Sales trend (net of refunds, grouped by the date the sale/refund happened)
        var trend = snapshot.Transactions
            .GroupBy(transaction => transaction.OccurredAt.Date)
            .ToDictionary(
                group => group.Key,
                group => (Sales: group.Sum(transaction => transaction.Subtotal - transaction.DiscountTotal), Count: group.Count()));

        foreach (var refund in snapshot.RefundLines)
        {
            var date = refund.OccurredAt.Date;
            var current = trend.GetValueOrDefault(date);
            trend[date] = (current.Sales + refund.Revenue, current.Count);
        }

        var salesTrend = trend
            .OrderBy(item => item.Key)
            .Select(item => new SalesTrendItemDto(item.Key, item.Value.Sales, item.Value.Count))
            .ToList();

        // 4. Payment methods
        var paymentsQuery = _dbContext.Payments
            .AsNoTracking()
            .Where(p => (p.Transaction.Status == TransactionStatus.Completed || p.Transaction.Status == TransactionStatus.Refunded)
                        && p.Transaction.CreatedAt >= startUtc 
                        && p.Transaction.CreatedAt <= endUtc);

        if (outletId.HasValue)
        {
            paymentsQuery = paymentsQuery.Where(p => p.Transaction.OutletId == outletId.Value);
        }

        var paymentsData = await paymentsQuery
            .Select(p => new { p.Method, p.Amount })
            .ToListAsync(ct);

        var paymentMethods = paymentsData
            .GroupBy(p => p.Method)
            .Select(g => new PaymentMethodDistributionDto(
                g.Key,
                g.Sum(p => p.Amount),
                g.Count()
            ))
            .OrderByDescending(x => x.Amount)
            .ToList();

        // 5. Sales channels (net of refunds)
        var channels = snapshot.Transactions
            .GroupBy(transaction => transaction.Channel)
            .ToDictionary(
                group => group.Key,
                group => (Amount: group.Sum(transaction => transaction.Subtotal - transaction.DiscountTotal), Count: group.Count()));

        foreach (var refund in snapshot.RefundLines)
        {
            var current = channels.GetValueOrDefault(refund.Channel);
            channels[refund.Channel] = (current.Amount + refund.Revenue, current.Count);
        }

        var salesChannels = channels
            .Select(item => new ChannelDistributionDto(item.Key, item.Value.Amount, item.Value.Count))
            .OrderByDescending(x => x.Amount)
            .ToList();

        // 6. Top products (net qty and revenue after discounts and refunds)
        var topProducts = snapshot.NetLines
            .GroupBy(line => new { line.ProductId, line.ProductName, line.Sku })
            .Select(group => new TopProductDto(
                group.Key.ProductId,
                group.Key.ProductName,
                group.Key.Sku,
                group.Sum(line => line.Qty),
                group.Sum(line => line.Revenue)
            ))
            .OrderByDescending(product => product.QtySold)
            .Take(5)
            .ToList();

        // 7. Top categories (net sales per category)
        var categoryTransactionCounts = snapshot.Transactions
            .SelectMany(transaction => transaction.Items)
            .GroupBy(line => line.CategoryId)
            .ToDictionary(
                group => group.Key,
                group => group.Select(line => line.TransactionId).Distinct().Count());

        var topCategoriesGrouped = snapshot.NetLines
            .GroupBy(line => line.CategoryId)
            .Select(group =>
            {
                var first = group.First();
                var totalRevenue = group.Sum(line => line.Revenue);
                var totalQty = group.Sum(line => line.Qty);
                var contribution = totalSales > 0 ? (totalRevenue / totalSales) * 100 : 0;
                return new TopCategoryDto(
                    group.Key,
                    first.CategoryName,
                    totalRevenue,
                    totalQty,
                    categoryTransactionCounts.GetValueOrDefault(group.Key),
                    Math.Round(contribution, 2)
                );
            })
            .OrderByDescending(category => category.TotalRevenue)
            .Take(5)
            .ToList();

        // 8. Outlet comparisons (net of refunds)
        var outletComparisons = new List<OutletSalesComparisonDto>();
        if (!outletId.HasValue)
        {
            var outlets = snapshot.Transactions
                .GroupBy(transaction => transaction.OutletId)
                .ToDictionary(
                    group => group.Key,
                    group => (Name: group.First().OutletName, Sales: group.Sum(transaction => transaction.Subtotal - transaction.DiscountTotal), Count: group.Count()));

            foreach (var refund in snapshot.RefundLines)
            {
                var current = outlets.GetValueOrDefault(refund.OutletId);
                outlets[refund.OutletId] = (current.Name ?? refund.OutletName, current.Sales + refund.Revenue, current.Count);
            }

            outletComparisons = outlets
                .Select(item => new OutletSalesComparisonDto(
                    item.Key,
                    item.Value.Name,
                    item.Value.Sales,
                    item.Value.Count))
                .OrderByDescending(outlet => outlet.TotalSales)
                .ToList();
        }

        return new DashboardSummaryDto(
            totalSales,
            totalTransactions,
            avgOrderValue,
            grossProfit,
            grossMargin,
            salesTrend,
            paymentMethods,
            salesChannels,
            topProducts,
            outletComparisons,
            topCategoriesGrouped
        );
    }

    public async Task<RoleDashboardDto> GetRoleSummaryAsync(
        string role,
        Guid userId,
        Guid? outletId, 
        DateTime startDate, 
        DateTime endDate, 
        CancellationToken ct = default)
    {
        if (role == "Owner" || role == "Admin")
        {
            var ownerData = await GetSummaryAsync(outletId, startDate, endDate, ct);
            return new RoleDashboardDto(role, OwnerData: ownerData);
        }
        else if (role == "Keuangan")
        {
            var keuanganData = await GetKeuanganDashboardAsync(outletId, startDate, endDate, ct);
            return new RoleDashboardDto(role, KeuanganData: keuanganData);
        }
        else if (role == "Gudang")
        {
            var gudangData = await GetGudangDashboardAsync(outletId, ct);
            return new RoleDashboardDto(role, GudangData: gudangData);
        }
        else // Kasir / KepalaCabang / fallback
        {
            var kasirData = await GetKasirDashboardAsync(userId, outletId, ct);
            return new RoleDashboardDto(role, KasirData: kasirData);
        }
    }

    private async Task<KeuanganDashboardDto> GetKeuanganDashboardAsync(
        Guid? outletId, 
        DateTime startDate, 
        DateTime endDate, 
        CancellationToken ct)
    {
        var startUtc = DateTime.SpecifyKind(startDate.Date, DateTimeKind.Utc);
        var endUtc = DateTime.SpecifyKind(endDate.Date.AddDays(1).AddTicks(-1), DateTimeKind.Utc);

        // 1. Cash on hand estimation (completed cash transactions - completed cash POs)
        var cashIn = await _dbContext.Payments
            .AsNoTracking()
            .Where(p => p.Method == PaymentMethod.Cash && p.Transaction.Status == TransactionStatus.Completed)
            .Where(p => !outletId.HasValue || p.Transaction.OutletId == outletId.Value)
            .SumAsync(p => p.Amount, ct);

        var cashOut = await _dbContext.PurchaseOrders
            .AsNoTracking()
            .Where(po => po.PaymentType == PurchaseOrderPaymentType.Cash && po.Status == PurchaseOrderStatus.Completed)
            .Where(po => !outletId.HasValue || po.OutletId == outletId.Value)
            .SumAsync(po => po.TotalAmount, ct);

        var cashOnHand = cashIn - cashOut;

        // 2. Purchases in range
        var poQuery = _dbContext.PurchaseOrders
            .AsNoTracking()
            .Where(po => po.Status == PurchaseOrderStatus.Completed && po.PoDate >= startUtc && po.PoDate <= endUtc);

        if (outletId.HasValue)
        {
            poQuery = poQuery.Where(po => po.OutletId == outletId.Value);
        }

        var totalPurchases = await poQuery.SumAsync(po => po.TotalAmount, ct);

        // 3. Supplier Debt Summary
        var debtQuery = _dbContext.SupplierDebts
            .AsNoTracking()
            .Where(d => d.Status != SupplierDebtStatus.Paid);

        if (outletId.HasValue)
        {
            debtQuery = debtQuery.Where(d => d.PurchaseOrder.OutletId == outletId.Value);
        }

        var totalSupplierDebt = await debtQuery.SumAsync(d => d.RemainingAmount, ct);

        // 4. Upcoming Debts
        var upcomingDebts = await debtQuery
            .OrderBy(d => d.DueDate)
            .Take(5)
            .Select(d => new UpcomingDebtDto(
                d.Id,
                d.Supplier.Name,
                d.PurchaseOrder.PoNumber,
                d.DueDate,
                d.RemainingAmount
            ))
            .ToListAsync(ct);

        // 5. Top Suppliers
        var topSuppliersData = await poQuery
            .GroupBy(po => po.SupplierId)
            .Select(g => new {
                SupplierId = g.Key,
                TotalPurchaseAmount = g.Sum(po => po.TotalAmount),
                PurchaseCount = g.Count()
            })
            .OrderByDescending(x => x.TotalPurchaseAmount)
            .Take(5)
            .ToListAsync(ct);

        var supplierIds = topSuppliersData.Select(x => x.SupplierId).ToList();
        var suppliers = await _dbContext.Suppliers
            .Where(s => supplierIds.Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, s => s.Name, ct);

        var topSuppliers = topSuppliersData.Select(x => new TopSupplierDto(
            x.SupplierId,
            suppliers.TryGetValue(x.SupplierId, out var name) ? name : "Unknown",
            x.TotalPurchaseAmount,
            x.PurchaseCount
        )).ToList();

        // 6. Purchase Trend
        var poTrendData = await poQuery
            .Select(po => new { po.PoDate, po.TotalAmount })
            .ToListAsync(ct);

        var purchaseTrend = poTrendData
            .GroupBy(po => po.PoDate.Date)
            .Select(g => new SalesTrendItemDto(
                g.Key,
                g.Sum(po => po.TotalAmount),
                g.Count()
            ))
            .OrderBy(x => x.Date)
            .ToList();

        return new KeuanganDashboardDto(
            cashOnHand,
            totalPurchases,
            totalSupplierDebt,
            upcomingDebts,
            topSuppliers,
            purchaseTrend
        );
    }

    private async Task<GudangDashboardDto> GetGudangDashboardAsync(Guid? outletId, CancellationToken ct)
    {
        // 1. Total active products
        var totalProducts = await _dbContext.Products.AsNoTracking().CountAsync(ct);

        // 2. Low stock alert count
        var stockQuery = _dbContext.InventoryStocks.AsNoTracking();
        if (outletId.HasValue)
        {
            stockQuery = stockQuery.Where(s => s.OutletId == outletId.Value);
        }

        var lowStockAlertsCount = await stockQuery.CountAsync(s => s.QtyOnHand <= s.MinStockAlert, ct);

        // 3. Pending PO receipts
        var poQuery = _dbContext.PurchaseOrders
            .AsNoTracking()
            .Where(po => po.Status == PurchaseOrderStatus.Draft || po.Status == PurchaseOrderStatus.Pending);

        if (outletId.HasValue)
        {
            poQuery = poQuery.Where(po => po.OutletId == outletId.Value);
        }

        var pendingPurchaseOrdersCount = await poQuery.CountAsync(ct);

        // 4. Active consignments
        var consignmentQuery = _dbContext.Consignments
            .AsNoTracking()
            .Where(c => c.Status == ConsignmentStatus.Received);

        if (outletId.HasValue)
        {
            consignmentQuery = consignmentQuery.Where(c => c.OutletId == outletId.Value);
        }

        var activeConsignmentsCount = await consignmentQuery.CountAsync(ct);

        // 5. Pending stock transfers
        var transferQuery = _dbContext.StockTransfers
            .AsNoTracking()
            .Where(t => t.Status == StockTransferStatus.Pending);

        if (outletId.HasValue)
        {
            transferQuery = transferQuery.Where(t => t.FromOutletId == outletId.Value || t.ToOutletId == outletId.Value);
        }

        var pendingStockTransfersCount = await transferQuery.CountAsync(ct);

        // 6. Low stock products list
        var lowStockProducts = await stockQuery
            .Where(s => s.QtyOnHand <= s.MinStockAlert)
            .OrderBy(s => s.QtyOnHand)
            .Take(10)
            .Select(s => new LowStockProductDto(
                s.ProductId,
                s.Product.Name,
                s.Product.Sku,
                s.QtyOnHand,
                s.MinStockAlert
            ))
            .ToListAsync(ct);

        return new GudangDashboardDto(
            totalProducts,
            lowStockAlertsCount,
            pendingPurchaseOrdersCount,
            activeConsignmentsCount,
            pendingStockTransfersCount,
            lowStockProducts
        );
    }

    private async Task<KasirDashboardDto> GetKasirDashboardAsync(Guid userId, Guid? outletId, CancellationToken ct)
    {
        var activeSession = await _dbContext.CashierSessions
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.UserId == userId && s.Status == CashierSessionStatus.Open && (!outletId.HasValue || s.OutletId == outletId.Value), ct);

        if (activeSession == null)
        {
            return new KasirDashboardDto(
                ActiveSession: false,
                SessionId: null,
                OpeningCash: 0,
                TotalSalesThisSession: 0,
                TotalTransactionsThisSession: 0,
                PaymentMethodsThisSession: new List<PaymentMethodDistributionDto>(),
                RecentTransactions: new List<RecentTransactionDto>()
            );
        }

        var sessionTransactionsQuery = _dbContext.Transactions
            .AsNoTracking()
            .Where(t => t.CashierSessionId == activeSession.Id && t.Status == TransactionStatus.Completed);

        var sessionTransactions = await sessionTransactionsQuery
            .Select(t => new { t.GrandTotal })
            .ToListAsync(ct);

        var totalSalesThisSession = sessionTransactions.Sum(t => t.GrandTotal);
        var totalTransactionsThisSession = sessionTransactions.Count;

        // Payment Method Distribution
        var paymentsData = await _dbContext.Payments
            .AsNoTracking()
            .Where(p => p.Transaction.CashierSessionId == activeSession.Id && p.Transaction.Status == TransactionStatus.Completed)
            .Select(p => new { p.Method, p.Amount })
            .ToListAsync(ct);

        var paymentMethodsThisSession = paymentsData
            .GroupBy(p => p.Method)
            .Select(g => new PaymentMethodDistributionDto(
                g.Key,
                g.Sum(p => p.Amount),
                g.Count()
            ))
            .OrderByDescending(x => x.Amount)
            .ToList();

        // Recent Transactions
        var recentTransactions = await _dbContext.Transactions
            .AsNoTracking()
            .Where(t => t.CashierSessionId == activeSession.Id && t.Status == TransactionStatus.Completed)
            .OrderByDescending(t => t.CreatedAt)
            .Take(5)
            .Select(t => new RecentTransactionDto(
                t.Id,
                t.TransactionNumber,
                t.CreatedAt,
                t.GrandTotal,
                t.Payments.Select(p => p.Method).FirstOrDefault() ?? "cash"
            ))
            .ToListAsync(ct);

        return new KasirDashboardDto(
            ActiveSession: true,
            SessionId: activeSession.Id,
            OpeningCash: activeSession.OpeningCash,
            TotalSalesThisSession: totalSalesThisSession,
            TotalTransactionsThisSession: totalTransactionsThisSession,
            PaymentMethodsThisSession: paymentMethodsThisSession,
            RecentTransactions: recentTransactions
        );
    }
}
