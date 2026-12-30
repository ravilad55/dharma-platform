using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// A payment provider in memory, for tests only. It behaves as real ones do in the points that matter: it knows an attempt by our reference, repeats a creation without a second
/// payment, signs its notifications with a time, and can be slow, silent or wrong. No money and no network. It proves nothing about a real provider.
/// </summary>
internal sealed class TestPaymentGateway : IPaymentGateway
{
    public const string SignatureHeader = "X-Test-Signature";
    public static readonly TimeSpan OldestSignature = TimeSpan.FromMinutes(5);
    private readonly byte[] secret = RandomNumberGenerator.GetBytes(32);
    private readonly ConcurrentDictionary<Guid, GatewayPayment> payments = new();

    public string Code => "test";
    /// <summary>The next creations reach the provider, but their answer is lost.</summary>
    public bool LosesAnswers { get; set; }
    /// <summary>Every call fails as with a broken connection.</summary>
    public bool IsDown { get; set; }
    /// <summary>Every creation is refused for certain.</summary>
    public bool Refuses { get; set; }
    /// <summary>Runs before a creation is answered.</summary>
    public Func<CancellationToken, Task>? Delay { get; set; }
    /// <summary>Runs before a question is answered.</summary>
    public Func<CancellationToken, Task>? FetchDelay { get; set; }
    public ConcurrentQueue<GatewayPaymentRequest> Requests { get; } = new();
    private int fetches;
    public int Fetches => fetches;
    public string SecretText => Convert.ToHexString(secret);
    public int Payments => payments.Count;

    public async Task<GatewayCheckout> CreateAsync(GatewayPaymentRequest request, CancellationToken cancellationToken)
    {
        if (Delay is { } delay) await delay(cancellationToken);
        if (IsDown) throw new GatewayUnavailableException("connection refused");
        if (Refuses) throw new GatewayRefusedException("not allowed");
        Requests.Enqueue(request);
        var payment = payments.GetOrAdd(request.AttemptId, _ => new GatewayPayment(GatewayPaymentState.Open, $"order_{Guid.NewGuid():N}"));
        return LosesAnswers
            ? throw new GatewayUnavailableException("timeout")
            : new GatewayCheckout(payment.GatewayOrderId!, new Dictionary<string, string> { ["publicKey"] = "test_public_key", ["session"] = $"session-of-{request.AttemptId:N}" });
    }

    public async Task<GatewayPayment> FetchAsync(Guid attemptId, string? gatewayOrderId, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref fetches);
        if (FetchDelay is { } delay) await delay(cancellationToken);
        return IsDown ? throw new GatewayUnavailableException("connection refused") : payments.GetValueOrDefault(attemptId) ?? new GatewayPayment(GatewayPaymentState.Unknown);
    }

    public GatewayNotification ReadNotification(ReadOnlyMemory<byte> body, Func<string, string?> header, DateTimeOffset now)
    {
        if (header(SignatureHeader)?.Split('.') is not [var time, var signature] || !long.TryParse(time, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)) throw new GatewaySignatureException();
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Sign(body.Span, seconds)), Encoding.ASCII.GetBytes(signature))) throw new GatewaySignatureException();
        if ((now - DateTimeOffset.FromUnixTimeSeconds(seconds)).Duration() > OldestSignature) throw new GatewaySignatureException();
        var content = JsonDocument.Parse(body).RootElement;
        return new GatewayNotification(content.GetProperty("id").GetString()!, content.GetProperty("type").GetString()!, content.GetProperty("reference").GetGuid(), null, content.GetProperty("at").GetDateTimeOffset());
    }

    /// <summary>The customer pays at the provider. Dharma does not know it yet.</summary>
    public void Pay(Guid attempt, DateTimeOffset at, long? amount = null, string currency = "INR", string? payment = null) => payments[attempt] = payments[attempt] with
    {
        State = GatewayPaymentState.Succeeded, GatewayPaymentId = payment ?? $"pay_{Guid.NewGuid():N}", AmountMinor = amount ?? Requests.First(request => request.AttemptId == attempt).AmountMinor, Currency = currency, PaidAt = at, FailureCode = null
    };

    public void Fail(Guid attempt, string code = "declined_by_bank") => payments[attempt] = payments[attempt] with { State = GatewayPaymentState.Failed, FailureCode = code };

    /// <summary>The provider says something that does not fit to what it said before.</summary>
    public void Contradict(Guid attempt) => payments[attempt] = payments[attempt] with { GatewayOrderId = "order_of_somebody_else" };

    public (byte[] Body, string Signature) Notify(Guid attempt, string type, DateTimeOffset signedAt, string? id = null)
    {
        // With the name of a payer, as real ones have: it must be found nowhere afterwards.
        var body = JsonSerializer.SerializeToUtf8Bytes(new { id = id ?? $"evt_{Guid.NewGuid():N}", type, reference = attempt, at = signedAt, payer = "Private Payer", vpa = "private@upi" });
        return (body, $"{signedAt.ToUnixTimeSeconds()}.{Sign(body, signedAt.ToUnixTimeSeconds())}");
    }

    private string Sign(ReadOnlySpan<byte> body, long seconds)
    {
        using var hash = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, secret);
        hash.AppendData(Encoding.ASCII.GetBytes($"{seconds}."));
        hash.AppendData(body);
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
