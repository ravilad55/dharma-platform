using System.Collections.Concurrent;
using Dharma.Infrastructure.Persistence;
using Dharma.Order.Application;
using Dharma.Order.Domain;
using Dharma.PoojaSamagri.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// Orders for the database-free admin host. The real <see cref="EfStaffOrderReadStore"/> reads them, on EF's in-memory provider, so its filters,
/// sorting and projections are the ones under test. What MySQL makes of them is in StaffOrderSqlTests and StaffOrderListMySqlTests.
/// </summary>
public sealed class InMemoryOrders
{
    private readonly DbContextOptions<DharmaDbContext> options = new DbContextOptionsBuilder<DharmaDbContext>().UseInMemoryDatabase($"orders-{Guid.NewGuid():N}").Options;

    private DharmaDbContext NewContext() => new(options);

    internal IStaffOrderReadStore NewStore() => new EfStaffOrderReadStore(NewContext());

    /// <summary>A shop, operated by Dharma when there is no owner.</summary>
    public async Task AddShopAsync(Guid id, Guid? owner, string name)
    {
        await using var db = NewContext();
        db.PoojaShops.Add(new PoojaShopRecord { Id = id, OwnerUserId = owner, OperatedBy = owner is null ? ShopOperatedBy.Dharma : ShopOperatedBy.Partner, Name = name, IsActive = true });
        await db.SaveChangesAsync();
    }

    public async Task<Guid> AddOrderAsync(Guid shop, string number, OrderStatus status, DateTimeOffset createdAt, int lines = 1, DateTimeOffset? deadline = null)
    {
        await using var db = NewContext();
        var order = new OrderRecord
        {
            Id = Guid.NewGuid(), OrderNumber = number, CustomerId = Recipient.Id, ShopId = shop, Status = status, Subtotal = 100m * lines, TotalAmount = 100m * lines,
            CreatedAtUtc = createdAt, UpdatedAtUtc = createdAt, ReservationExpiresAtUtc = deadline
        };
        db.Orders.Add(order);
        for (var line = 1; line <= lines; line++)
            db.OrderItems.Add(new OrderItemRecord { Id = Guid.NewGuid(), OrderId = order.Id, ProductId = Guid.NewGuid(), ProductNameSnapshot = $"Diya {line}", SkuSnapshot = $"DIYA-{line}", Quantity = 2, UnitPrice = 50m, LineTotal = 100m });
        db.OrderAddresses.Add(new OrderAddressRecord
        {
            Id = Guid.NewGuid(), OrderId = order.Id, ContactName = Recipient.Name, ContactPhone = Recipient.Phone, AddressLine1 = Recipient.Line1, AddressLine2 = Recipient.Line2,
            City = Recipient.City, State = "MH", PostalCode = Recipient.PostalCode, Latitude = 18.520431m, Longitude = 73.856744m
        });
        db.OrderStatusHistory.Add(new OrderStatusHistoryRecord { Id = Guid.NewGuid(), OrderId = order.Id, ToStatus = OrderStatus.Pending, Actor = "customer", CreatedAtUtc = createdAt });
        await db.SaveChangesAsync();
        return order.Id;
    }

    /// <summary>The customer of every order, with values that occur nowhere else.</summary>
    public static class Recipient
    {
        public const string Name = "Ravindra Doorstep";
        public const string Phone = "+919812345678";
        public const string Line1 = "42 Hidden Lotus Lane";
        public const string Line2 = "Behind the Secret Temple";
        public const string City = "Kothrudville";
        public const string PostalCode = "411998";
        public static readonly Guid Id = Guid.Parse("c0ffee00-1111-4222-8333-444455556666");

        /// <summary>Only in the details of an order.</summary>
        public static readonly string[] ContactData = [Name, Phone, "9812345678", Line1, Line2, City, PostalCode];
        /// <summary>In no staff answer at all: the account of the customer and the exact position.</summary>
        public static readonly string[] Internal = [Id.ToString(), "18.520431", "73.856744"];
        public static readonly string[] Everything = [.. ContactData, .. Internal];
    }
}

/// <summary>Everything the host has logged from Debug up, more than any configuration writes.</summary>
public sealed class CapturedLogs : ILoggerProvider
{
    public ConcurrentQueue<Entry> Entries { get; } = new();

    public ILogger CreateLogger(string categoryName) => new Logger(categoryName, Entries);

    public void Dispose()
    {
    }

    public sealed record Entry(string Category, LogLevel Level, string Text);

    private sealed class Logger(string category, ConcurrentQueue<Entry> entries) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            entries.Enqueue(new Entry(category, logLevel, $"{formatter(state, exception)} {exception}"));
    }
}
