using CloneEbay.Services.Accounts;
using CloneEbay.Services.Admin;
using CloneEbay.Services.Auctions;
using CloneEbay.Services.Catalog;
using CloneEbay.Services.Feedbacks;
using CloneEbay.Services.Common;
using CloneEbay.Services.Interaction;
using CloneEbay.Services.Messaging;
using CloneEbay.Services.Orders;
using CloneEbay.Services.Payments;
using CloneEbay.Services.Selling;
using CloneEbay.Services.Shipping;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CloneEbay.Services;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddCloneEbayServices(this IServiceCollection s, IConfiguration config)
    {
        s.Configure<EmailOptions>(config.GetSection("Email"));
        s.Configure<PaymentOptions>(config.GetSection("Payment"));
        s.Configure<ShippingOptions>(config.GetSection("Shipping"));
        s.Configure<AuctionOptions>(config.GetSection("Auction"));
        s.Configure<FeedbackOptions>(config.GetSection("Feedback"));
        s.Configure<Cases.CaseOptions>(config.GetSection("Cases"));
        s.Configure<Finance.FeeOptions>(config.GetSection("Fees"));
        s.Configure<Limits.LimitOptions>(config.GetSection("Limits"));
        s.Configure<Common.CaptchaOptions>(config.GetSection("Captcha"));
        s.AddHttpClient<Common.CaptchaVerifier>(c => c.Timeout = TimeSpan.FromSeconds(5));

        s.AddMemoryCache();
        s.AddSingleton<IClock, SystemClock>();
        s.AddSingleton<IEmailSender, EmailSender>();

        // Payment plug-ins: add a new IPaymentGateway here to support another provider.
        s.AddSingleton<PayPalSimulatorGateway>();
        s.AddSingleton<IPaymentGateway>(sp => sp.GetRequiredService<PayPalSimulatorGateway>());
        s.AddSingleton<IPaymentGateway, CodGateway>();

        // Shipping plug-ins.
        s.AddSingleton<IShippingProvider, SimulatedCarrierProvider>();

        s.AddScoped<NotificationService>();
        s.AddScoped<AccountService>();
        s.AddScoped<CatalogService>();
        s.AddScoped<CartService>();
        s.AddScoped<OrderService>();
        s.AddScoped<ShippingService>();
        s.AddScoped<ReviewService>();
        s.AddScoped<FeedbackService>();
        s.AddScoped<ChatService>();
        s.AddSingleton<MessageCrypto>();
        s.AddScoped<Cases.CaseService>();
        s.AddScoped<Finance.FinanceService>();
        s.AddScoped<Limits.LimitService>();
        s.AddScoped<AuctionService>();
        s.AddScoped<SupportService>();
        s.AddScoped<SellerService>();
        s.AddScoped<AdminService>();
        return s;
    }
}
