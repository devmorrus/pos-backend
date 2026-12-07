using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using MorrusPOS.Application.Common.Interfaces;
using MorrusPOS.Application.Features.Auth;
using MorrusPOS.Application.Features.Users;
using MorrusPOS.Application.Features.Products;
using MorrusPOS.Application.Features.Transactions;
using MorrusPOS.Application.Features.Stock;
using MorrusPOS.Application.Features.Suppliers;
using MorrusPOS.Application.Features.Consignments;
using MorrusPOS.Application.Features.Dashboard;
using MorrusPOS.Application.Features.Reports;
using MorrusPOS.Application.Features.Channels;
using MorrusPOS.Application.Features.Pricing;
using MorrusPOS.Application.Features.Customers;
using MorrusPOS.Application.Features.Accounting;
using MorrusPOS.Application.Features.Analytics;
using MorrusPOS.Infrastructure.Persistence;
using MorrusPOS.Infrastructure.Options;
using MorrusPOS.Infrastructure.Services;

namespace MorrusPOS.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration config)
    {
        services.AddDbContext<AppDbContext>(options =>
            options.UseNpgsql(config.GetConnectionString("DefaultConnection")));

        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped(typeof(IRepository<>), typeof(GenericRepository<>));

        services.AddScoped<IPasswordHasher, BcryptPasswordHasher>();
        services.AddScoped<IJwtTokenService, JwtTokenService>();
        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<IUserService, UserService>();
        services.AddScoped<ICategoryService, CategoryService>();
        services.AddScoped<IProductService, ProductService>();
        services.AddScoped<IInventoryService, InventoryService>();
        services.AddScoped<IStockService, StockService>();
        services.AddScoped<IOnlineStockAvailabilityService, OnlineStockAvailabilityService>();
        services.AddScoped<IBufferStockService, BufferStockService>();
        services.AddScoped<ICashierSessionService, CashierSessionService>();
        services.AddScoped<ITransactionService, TransactionService>();
        services.AddScoped<IPricingService, PricingService>();
        services.AddScoped<IPricingAdminService, PricingAdminService>();
        services.AddScoped<ICustomerService, CustomerService>();
        services.AddScoped<IStockOpnameService, StockOpnameService>();
        services.AddScoped<IStockTransferService, StockTransferService>();

        // Fase 5 — Supplier, PO & Utang Usaha
        services.AddScoped<ISupplierService, SupplierService>();
        services.AddScoped<IPurchaseOrderService, PurchaseOrderService>();
        services.AddScoped<ISupplierDebtService, SupplierDebtService>();
        services.AddScoped<ISupplierReturnService, SupplierReturnService>();

        // Fase 6 — Barang Titipan / Konsinyasi
        services.AddScoped<IConsignmentService, ConsignmentService>();
        services.AddScoped<IConsignmentSettlementService, ConsignmentSettlementService>();
        services.AddScoped<IConsignmentReturnService, ConsignmentReturnService>();
        services.AddScoped<IChannelAccountService, ChannelAccountService>();
        services.AddScoped<IChannelSettlementService, ChannelSettlementService>();
        services.AddMemoryCache();
        services.AddDataProtection();
        services.AddOptions<GoBizOptions>()
            .Bind(config.GetSection(GoBizOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<GoBizOptions>, GoBizOptionsValidator>();
        services.AddScoped<IGoBizConfigProvider, GoBizConfigProvider>();
        services.AddScoped<IGoBizClientConfigService, GoBizClientConfigService>();
        services.AddScoped<IGoBizOAuthStateStore, GoBizOAuthStateStore>();
        services.AddScoped<IGoBizAuthService, GoBizAuthService>();
        services.AddHttpClient<IGoBizOAuthService, GoBizOAuthService>();
        services.AddHttpClient<IGoBizDirectAuthService, GoBizDirectAuthService>();
        services.AddHttpClient<IGoBizApiClient, GoBizApiClient>();
        services.AddScoped<IGoBizDirectIntegrationService, GoBizDirectIntegrationService>();
        services.AddScoped<IGoBizOrderWebhookService, GoBizOrderWebhookService>();

        // Fase 8 — Dashboard & Laporan
        services.AddScoped<IDashboardService, DashboardService>();
        services.AddScoped<IReportService, ReportService>();
        services.AddScoped<IAnalyticsService, AnalyticsService>();
        services.AddOptions<AnalyticsAiOptions>()
            .Bind(config.GetSection(AnalyticsAiOptions.SectionName))
            .Validate(options => options.IsValid(), "Konfigurasi AnalyticsAi tidak valid; gunakan HTTPS, model/key terisi, dan batas timeout/token yang valid.")
            .ValidateOnStart();
        services.AddHttpClient<IAiAnalysisService, AiAnalysisService>(client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            .RemoveAllLoggers();
        services.AddScoped<IChartOfAccountService, ChartOfAccountService>();
        services.AddScoped<ICashFlowService, CashFlowService>();
        services.AddScoped<ICashFlowPostingService, CashFlowPostingService>();
        services.AddScoped<IAccountingIntegrationService, AccountingIntegrationService>();

        return services;
    }
}
