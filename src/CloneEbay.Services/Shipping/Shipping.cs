using System.Security.Cryptography;
using CloneEbay.Data;
using CloneEbay.Data.Entities;
using CloneEbay.Services.Common;
using CloneEbay.Services.Orders;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CloneEbay.Services.Shipping;

public class ShippingOptions
{
    /// <summary>Key that the carrier must send in the X-Api-Key header of the webhook.</summary>
    public string WebhookApiKey { get; set; } = "change-me-carrier-webhook-key";
    /// <summary>Chance (0..1) that the simulated carrier API fails, to show the retry logic.</summary>
    public double SimulatedFailureRate { get; set; } = 0.3;
    public int MaxAttempts { get; set; } = 4;
    public int BaseDelayMs { get; set; } = 200;
}

public record ShipmentRequest(int OrderId, string ReceiverName, string? Phone, string Address, string Zone, int DeliveryDays);
public record ShipmentResult(string Carrier, string TrackingNumber, DateTime EstimatedArrival);

public class CarrierUnavailableException(string message) : Exception(message);

/// <summary>Plug-in point for a carrier. Register more implementations in DI.</summary>
public interface IShippingProvider
{
    string Name { get; }
    Task<ShipmentResult> CreateShipmentAsync(ShipmentRequest request, CancellationToken ct = default);
}

/// <summary>Simulated carrier API. It fails at random to imitate a network problem.</summary>
public class SimulatedCarrierProvider(IOptions<ShippingOptions> options) : IShippingProvider
{
    public string Name => "CE Express (simulated)";

    public async Task<ShipmentResult> CreateShipmentAsync(ShipmentRequest r, CancellationToken ct = default)
    {
        await Task.Delay(Random.Shared.Next(30, 120), ct); // network time
        if (Random.Shared.NextDouble() < options.Value.SimulatedFailureRate)
            throw new CarrierUnavailableException("Carrier API timeout (simulated)");
        var tracking = "CE" + DateTime.Now.ToString("yyMMdd") + RandomNumberGenerator.GetInt32(100000, 999999) + "VN";
        return new ShipmentResult(Name, tracking, DateTime.Now.Date.AddDays(r.DeliveryDays));
    }
}

public class ShippingService(CloneEbayDbContext db, IEnumerable<IShippingProvider> providers,
    IOptions<ShippingOptions> options, ILogger<ShippingService> logger)
{
    private readonly ShippingOptions _o = options.Value;

    /// <summary>Calls the carrier API with retry and exponential back-off, then saves ShippingInfo.</summary>
    public async Task<Result<ShippingInfo>> CreateShipmentAsync(OrderTable order, CancellationToken ct = default)
    {
        var provider = providers.First();
        var a = order.Address;
        var request = new ShipmentRequest(order.Id, a?.FullName ?? "", a?.Phone, a?.ToString() ?? "",
            Pricing.Zone(a), Pricing.DeliveryDays(a));

        for (var attempt = 1; attempt <= _o.MaxAttempts; attempt++)
        {
            try
            {
                var result = await provider.CreateShipmentAsync(request, ct);
                var info = new ShippingInfo
                {
                    OrderId = order.Id, Carrier = result.Carrier, TrackingNumber = result.TrackingNumber,
                    Status = "InTransit", EstimatedArrival = result.EstimatedArrival,
                };
                db.ShippingInfos.Add(info);
                await db.SaveChangesAsync(ct);
                logger.LogInformation("Shipment created for order {OrderId}: {Tracking} (attempt {Attempt})",
                    order.Id, result.TrackingNumber, attempt);
                return Result<ShippingInfo>.Success(info);
            }
            catch (CarrierUnavailableException ex)
            {
                logger.LogWarning("Carrier call failed for order {OrderId}, attempt {Attempt}/{Max}: {Error}",
                    order.Id, attempt, _o.MaxAttempts, ex.Message);
                if (attempt < _o.MaxAttempts)
                    await Task.Delay(_o.BaseDelayMs * (1 << (attempt - 1)), ct);
            }
        }
        logger.LogError("Carrier failed {Max} times for order {OrderId}", _o.MaxAttempts, order.Id);
        return Result<ShippingInfo>.Fail("The carrier is not available now. Please try again later.");
    }
}
