using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hcm.Application;
using Hcm.Domain;

namespace Hcm.Infrastructure;

public sealed record SmtpSettings(string? Host, int Port, string? User, string? Password, string From, bool UseTls = true);

public sealed class SmtpEmailSender(SmtpSettings settings) : IEmailSender
{
    public bool IsConfigured => !string.IsNullOrWhiteSpace(settings.Host);
    public async Task Send(string to, string subject, string body, CancellationToken ct = default)
    {
        if (!IsConfigured) throw new InvalidOperationException("Smtp:Host is not set.");
        using var client = new SmtpClient(settings.Host!, settings.Port) { EnableSsl = settings.UseTls };
        if (!string.IsNullOrEmpty(settings.User)) client.Credentials = new NetworkCredential(settings.User, settings.Password);
        using var message = new MailMessage(settings.From, to, subject, body);
        await client.SendMailAsync(message, ct);
    }
}

public sealed record RazorpaySettings(string? KeyId, string? KeySecret, string? WebhookSecret);

public sealed class RazorpayGateway(RazorpaySettings settings, HttpClient http) : IPaymentGateway
{
    // All three are needed. Without the webhook secret a payment could be taken but never confirmed.
    public bool IsConfigured => !string.IsNullOrWhiteSpace(settings.KeyId) && !string.IsNullOrWhiteSpace(settings.KeySecret)
        && !string.IsNullOrWhiteSpace(settings.WebhookSecret);
    public string PublicKey => settings.KeyId ?? "";

    public async Task<string> CreateOrder(Invoice invoice, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.razorpay.com/v1/orders")
        {
            Content = JsonContent.Create(new
            {
                amount = Paise(invoice.Total), currency = "INR", receipt = invoice.Number,
                // Copied onto the payment by Checkout and sent back in the webhook, which is how the invoice is found.
                notes = new { invoice = $"{invoice.TenantId}:{invoice.Id}" },
            }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{settings.KeyId}:{settings.KeySecret}")));
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return payload.RootElement.GetProperty("id").GetString()!;
    }

    public static long Paise(decimal rupees) => (long)Math.Round(rupees * 100m, 0, MidpointRounding.AwayFromZero);

    public CapturedPayment? ReadWebhook(string body, string? signature)
    {
        if (string.IsNullOrWhiteSpace(settings.WebhookSecret)) throw new UnauthorizedAccessException("Razorpay:WebhookSecret is not set.");
        var expected = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(settings.WebhookSecret), Encoding.UTF8.GetBytes(body))).ToLowerInvariant();
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes((signature ?? "").ToLowerInvariant())))
            throw new UnauthorizedAccessException("The Razorpay signature does not match.");
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.GetProperty("event").GetString() != "payment.captured") return null;
            var entity = doc.RootElement.GetProperty("payload").GetProperty("payment").GetProperty("entity");
            var note = (entity.GetProperty("notes").GetProperty("invoice").GetString() ?? "").Split(':');
            if (note.Length != 2 || !Guid.TryParse(note[0], out var tenantId) || !Guid.TryParse(note[1], out var invoiceId)) return null;
            return new CapturedPayment(tenantId, invoiceId, entity.GetProperty("order_id").GetString() ?? "", entity.GetProperty("id").GetString() ?? "",
                entity.GetProperty("amount").GetInt64() / 100m, entity.GetProperty("currency").GetString() ?? "");
        }
        // Genuine, but not a payment for an invoice of ours, such as one taken by hand in the Razorpay dashboard.
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { return null; }
    }
}

public sealed record AssistantSettings(string? Endpoint, string? ApiKey, string? Model);

/// <summary>Asks an OpenAI-compatible chat endpoint. Only the facts passed in are sent, and never names or numbers of people.</summary>
public sealed class AssistantClient(AssistantSettings settings, HttpClient http)
{
    public bool IsConfigured => !string.IsNullOrWhiteSpace(settings.Endpoint) && !string.IsNullOrWhiteSpace(settings.ApiKey);

    public async Task<string?> Ask(string facts, string question, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, settings.Endpoint)
        {
            Content = JsonContent.Create(new
            {
                model = settings.Model,
                messages = new[]
                {
                    new { role = "system", content = "You are the India HCM assistant. Answer briefly, using only these facts: " + facts },
                    new { role = "user", content = question },
                },
            }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return payload.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString();
    }
}
