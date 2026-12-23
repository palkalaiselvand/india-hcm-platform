using Hcm.Application;
using Hcm.Domain;

namespace Hcm.Api.Endpoints;

public sealed record ApiKeyRequest(string? Name, string[]? Scopes);
public sealed record WebhookRequest(string? Url, string[]? Events);
public sealed record SubscribeRequest(string? PlanId);
public sealed record AskRequest(string? Question);

/// <summary>Integrations, the public API, notifications, the audit log and workspace totals.</summary>
public static class PlatformEndpoints
{
    public static readonly string[] WebhookEvents = ["employee.created", "leave.approved", "payroll.approved", "payroll.paid"];

    public static void MapPlatform(this RouteGroupBuilder api)
    {
        MapIntegrations(api.MapGroup("/marketplace"));

        api.MapGet("/public/employees", async (HttpRequest request, IPlatformStore platform, IPeopleStore people) =>
        {
            var raw = request.Headers["X-Api-Key"].ToString();
            var key = raw == "" ? null : await platform.FindApiKeyByHash(SecureToken.Hash(raw));
            if (key is null) return Reply.Error(401, "Send a valid API key in the X-Api-Key header.");
            if (!key.Scopes.Contains("employee.read")) return Reply.Error(403, "This key can’t read employees.");
            if (key.LastUsedAt is null || key.LastUsedAt < DateTimeOffset.UtcNow.AddMinutes(-5)) await platform.SaveApiKey(key with { LastUsedAt = DateTimeOffset.UtcNow });
            return Results.Ok((await people.ListEmployees(key.TenantId)).Select(e => new { e.EmployeeCode, e.FullName, e.Department, e.Designation, e.Status }));
        }).AllowAnonymous(); // authenticated by the API key above

        api.MapPost("/notifications/dispatch", async (Actor me, IServiceProvider services, ILogger<Program> log, CancellationToken ct) =>
        {
            var configured = services.GetRequiredService<IEmailSender>().IsConfigured;
            var (queued, sent, failed) = await NotificationDispatcher.Dispatch(services, me.TenantId, log, ct);
            return new { queued, sent, failed, note = configured ? null : "Email isn’t set up on this server. People still see these messages in the app." };
        }).Needs(Permissions.TenantAdmin);

        api.MapGet("/audit", async (string? search, string? area, DateTimeOffset? since, int? page, int? pageSize, Actor me, IAuditStore audit) =>
        {
            var (number, size) = Reply.Paging(page, pageSize);
            var result = await audit.QueryAudit(me.TenantId, new(search, area, since), number, size);
            return new { items = result.Items.Select(a => new { a.Id, a.At, a.Action, a.Area, title = a.Title == "" ? a.Action : a.Title, a.Detail, a.ActorName, a.Entity, a.EntityId }), total = result.Total, page = number, pageSize = size };
        }).Needs(Permissions.AuditRead);

        api.MapGet("/analytics/overview", async (Actor me, IPeopleStore people, IPayrollStore payroll, ITimeStore time, ITalentStore talent) =>
        {
            var employees = (await people.ListEmployees(me.TenantId)).Where(e => e.Status != EmployeeStatus.Exited).ToList();
            var assets = await talent.ListAssets(me.TenantId);
            var latest = me.Can(Permissions.PayrollRead) ? (await payroll.ListPayrollRuns(me.TenantId)).FirstOrDefault(r => !r.Duplicate) : null;
            return new
            {
                headcount = employees.Count, byDepartment = employees.GroupBy(e => e.Department).ToDictionary(g => g.Key, g => g.Count()), byStatus = employees.GroupBy(e => e.Status).ToDictionary(g => g.Key, g => g.Count()),
                openJobs = (await talent.ListJobs(me.TenantId)).Count(j => j.Status == "Open"), candidatesInPipeline = (await talent.ListCandidates(me.TenantId)).Count(c => c.Stage is not ("Hired" or "Rejected")),
                pendingLeave = (await time.ListLeave(me.TenantId)).Count(l => l.Status == RequestStatus.Pending), pendingExpenses = (await payroll.ListExpenses(me.TenantId)).Count(e => e.Status == RequestStatus.Pending),
                latestPayroll = latest is null ? null : new { latest.Month, latest.Status, latest.TotalGross, latest.TotalNet }, assetsAssigned = assets.Count(a => a.Status == "Assigned"), assetsAvailable = assets.Count(a => a.Status == "Available"),
            };
        }).Needs(Permissions.EmployeeRead);
    }

    private static void MapIntegrations(RouteGroupBuilder group)
    {
        // None of these connections exist yet. An install records that the workspace wants one, and says so.
        group.MapGet("/apps", async (Actor me, IPlatformStore platform) =>
        {
            var wanted = (await platform.ListInstalls(me.TenantId)).Where(i => i.Status != "Removed").Select(i => i.AppId).ToHashSet();
            return MarketplaceCatalogue.Apps.Select(a => new { a.Id, a.Name, a.Category, a.Description, a.Scopes, requested = wanted.Contains(a.Id), available = false });
        }).Needs(Permissions.TenantAdmin);
        group.MapPost("/apps/{appId}/request", async (string appId, Actor me, IPlatformStore platform, IAuditStore audit) =>
        {
            var app = MarketplaceCatalogue.Apps.FirstOrDefault(a => a.Id == appId) ?? throw Rule.NotFound();
            var existing = (await platform.ListInstalls(me.TenantId)).FirstOrDefault(i => i.AppId == appId);
            await platform.SaveInstall(new TenantAppInstall(existing?.Id ?? Guid.NewGuid(), me.TenantId, appId, "Requested", DateTimeOffset.UtcNow));
            await audit.AddAudit(me.Audit("marketplace.requested", "MarketplaceApp", appId, $"{app.Name} connection requested"));
            return new { requested = true };
        }).Needs(Permissions.TenantAdmin);

        group.MapGet("/api-keys", async (Actor me, IPlatformStore platform) => (await platform.ListApiKeys(me.TenantId)).Select(k => new { k.Id, k.Name, k.Prefix, k.Scopes, k.CreatedAt, k.LastUsedAt, k.Revoked })).Needs(Permissions.TenantAdmin);
        group.MapPost("/api-keys", async (ApiKeyRequest body, Actor me, IPlatformStore platform, IAuditStore audit) =>
        {
            var scopes = body.Scopes ?? ApiKeyScopes.All;
            new Checks().Required(body.Name, "name", "Name the key after what uses it.", 80).That(scopes.Length > 0 && scopes.All(ApiKeyScopes.All.Contains), "scopes", $"Choose from: {string.Join(", ", ApiKeyScopes.All)}.").ThrowIfFailed();
            var raw = "hcm_" + SecureToken.New(24);
            var key = new ApiKeyRecord(Guid.NewGuid(), me.TenantId, body.Name!.Trim(), SecureToken.Hash(raw), raw[..12], scopes, DateTimeOffset.UtcNow);
            await platform.SaveApiKey(key);
            await audit.AddAudit(me.Audit("api-key.created", "ApiKey", key.Id.ToString(), "API key created", $"{key.Name}, can {string.Join(", ", scopes.Select(s => s == "employee.read" ? "read employees" : s))}"));
            // Shown exactly once. Only its SHA-256 hash is stored.
            return new { id = key.Id, name = key.Name, apiKey = raw, scopes = key.Scopes };
        }).Needs(Permissions.TenantAdmin);
        group.MapPost("/api-keys/{id:guid}/revoke", async (Guid id, Actor me, IPlatformStore platform, IAuditStore audit) =>
        {
            var key = (await platform.ListApiKeys(me.TenantId)).FirstOrDefault(k => k.Id == id) ?? throw Rule.NotFound();
            await platform.SaveApiKey(key with { Revoked = true });
            await audit.AddAudit(me.Audit("api-key.revoked", "ApiKey", id.ToString(), "API key turned off", key.Name));
            return new { revoked = true };
        }).Needs(Permissions.TenantAdmin);

        group.MapGet("/webhooks", async (Actor me, IPlatformStore platform) => (await platform.ListWebhooks(me.TenantId)).Select(w => new { w.Id, w.Url, w.Events, w.Active, delivering = false })).Needs(Permissions.TenantAdmin);
        group.MapPost("/webhooks", async (WebhookRequest body, Actor me, IPlatformStore platform, IAuditStore audit) =>
        {
            var events = body.Events ?? ["payroll.approved"];
            new Checks().That(Uri.TryCreate(body.Url, UriKind.Absolute, out var uri) && uri.Scheme == "https", "url", "Enter an address that starts with https://.")
                .That(events.Length > 0 && events.All(WebhookEvents.Contains), "events", $"Choose from: {string.Join(", ", WebhookEvents)}.").ThrowIfFailed();
            var hook = new WebhookSubscription(Guid.NewGuid(), me.TenantId, body.Url!, events, SecureToken.New(16));
            await platform.SaveWebhook(hook);
            await audit.AddAudit(me.Audit("webhook.added", "Webhook", hook.Id.ToString(), "Webhook added", uri!.Host));
            return new { hook.Id, hook.Url, hook.Events, signingSecret = hook.Secret };
        }).Needs(Permissions.TenantAdmin);
        group.MapPost("/webhooks/{id:guid}/remove", async (Guid id, Actor me, IPlatformStore platform, IAuditStore audit) =>
        {
            var hook = (await platform.ListWebhooks(me.TenantId)).FirstOrDefault(w => w.Id == id) ?? throw Rule.NotFound();
            await platform.SaveWebhook(hook with { Active = false });
            await audit.AddAudit(me.Audit("webhook.removed", "Webhook", id.ToString(), "Webhook turned off"));
            return new { removed = true };
        }).Needs(Permissions.TenantAdmin);
    }

    // ---- Billing ----
    public static void MapBilling(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/billing");
        group.MapGet("/plans", () => PricingPlans.All).AllowAnonymous(); // shown on the public landing page
        group.MapPost("/subscribe", async (SubscribeRequest body, Actor me, IPlatformStore platform, IPeopleStore people, ITenantStore tenants, IAuditStore audit) =>
        {
            var plan = PricingPlans.Find(body.PlanId) ?? throw Rule.Invalid("Choose one of the plans shown.", "planId");
            var current = await platform.GetSubscription(me.TenantId);
            if (current?.PlanId == plan.Id && current.Status == "Active" && current.CurrentPeriodEnd > IndiaTime.Today()) throw Rule.Conflict($"You’re already on the {plan.Name} plan.");
            var headcount = Math.Max(await people.CountEmployees(me.TenantId), plan.MinEmployees);
            var subtotal = plan.PricePerEmployeeMonthly * headcount;
            var gst = Math.Round(subtotal * PricingPlans.GstPercent / 100m, 2, MidpointRounding.AwayFromZero);
            var today = IndiaTime.Today();
            var subscription = new Subscription(current?.Id ?? Guid.NewGuid(), me.TenantId, plan.Id, headcount, "Active", today.AddMonths(1));
            var invoice = new Invoice(Guid.NewGuid(), me.TenantId, $"INV-{today:yyyyMM}-{(await platform.ListInvoices(me.TenantId)).Count + 1:D4}", plan.Id, headcount, subtotal, gst, subtotal + gst, "Issued", today);
            await platform.SaveInvoice(invoice);
            await platform.SaveSubscription(subscription);
            if (await tenants.FindTenant(me.TenantId) is { } tenant) await tenants.UpdateTenant(tenant with { Plan = plan.Name });
            await audit.AddAudit(me.Audit("billing.plan", "Subscription", subscription.Id.ToString(), $"Plan changed to {plan.Name}", $"{headcount} people, {PayrollService.Rupees(invoice.Total)} a month"));
            return new { subscription, invoice };
        }).Needs(Permissions.TenantAdmin);
        group.MapGet("/invoices", async (Actor me, IPlatformStore platform, IPeopleStore people, IPaymentGateway gateway) => new
        {
            subscription = await platform.GetSubscription(me.TenantId), invoices = await platform.ListInvoices(me.TenantId), people = await people.CountEmployees(me.TenantId), paymentsEnabled = gateway.IsConfigured,
        }).Needs(Permissions.TenantAdmin);
        group.MapPost("/invoices/{id:guid}/pay", async (Guid id, Actor me, IPlatformStore platform, IPaymentGateway gateway, ILogger<Program> log, CancellationToken ct) =>
        {
            var invoice = await platform.FindInvoice(me.TenantId, id) ?? throw Rule.NotFound();
            if (invoice.Status == "Paid") throw Rule.Conflict("This invoice is already paid.");
            if (!gateway.IsConfigured) return Reply.Error(501, "Online payment isn’t set up on this server. The invoice is still open.");
            try
            {
                // One order for each invoice, so paying twice by accident is not possible.
                var order = invoice.PaymentOrderId ?? await gateway.CreateOrder(invoice, ct);
                if (invoice.PaymentOrderId is null) await platform.SaveInvoice(invoice with { PaymentOrderId = order });
                return Results.Ok(new { orderId = order, keyId = gateway.PublicKey, amount = invoice.Total, currency = "INR", number = invoice.Number, notes = new { invoice = $"{invoice.TenantId}:{invoice.Id}" } });
            }
            catch (HttpRequestException e)
            {
                log.LogError(e, "Razorpay did not create an order for invoice {InvoiceId}", id);
                return Reply.Error(502, "The payment provider isn’t answering. Try again in a few minutes.");
            }
        }).Needs(Permissions.TenantAdmin);

        // Anyone can call this address, so only the signature counts. No secret means every call is refused.
        group.MapPost("/razorpay/webhook", async (HttpRequest request, IPaymentGateway gateway, IPlatformStore platform, IAuditStore audit, ILogger<Program> log) =>
        {
            using var reader = new StreamReader(request.Body);
            CapturedPayment? payment;
            try { payment = gateway.ReadWebhook(await reader.ReadToEndAsync(), request.Headers["X-Razorpay-Signature"]); }
            catch (UnauthorizedAccessException) { return Reply.Error(401, "The signature is missing or wrong."); }
            if (payment is null) return Results.Ok(new { received = true });
            var invoice = await platform.FindInvoice(payment.TenantId, payment.InvoiceId);
            if (invoice is null || invoice.Status == "Paid") return Results.Ok(new { received = true });
            if (invoice.PaymentOrderId != payment.OrderId || RazorpayPaise(payment.Amount) != RazorpayPaise(invoice.Total) || payment.Currency != "INR")
            {
                log.LogWarning("Payment {PaymentId} does not match invoice {InvoiceId}, so it was not marked as paid", payment.PaymentId, invoice.Id);
                return Results.Ok(new { received = true });
            }
            await platform.SaveInvoice(invoice with { Status = "Paid", PaymentId = payment.PaymentId, PaidAt = DateTimeOffset.UtcNow });
            await audit.AddAudit(new AuditEntry(Guid.NewGuid(), invoice.TenantId, Guid.Empty, "billing.paid", "Invoice", invoice.Id.ToString(), DateTimeOffset.UtcNow, $"Invoice {invoice.Number} paid", PayrollService.Rupees(invoice.Total), "Razorpay"));
            return Results.Ok(new { received = true });
        }).AllowAnonymous();
    }
    private static long RazorpayPaise(decimal rupees) => Hcm.Infrastructure.RazorpayGateway.Paise(rupees);

    // ---- Assistant ----
    public static void MapAssistant(this RouteGroupBuilder api) => api.MapPost("/ai/ask", async (AskRequest body, Actor me, IPeopleStore people, ITimeStore time, IPayrollStore payroll, TimeService service,
        Hcm.Infrastructure.AssistantClient assistant, ILogger<Program> log, CancellationToken ct) =>
    {
        new Checks().Required(body.Question, "question", "Type a question.", 500).ThrowIfFailed();
        var q = body.Question!.Trim().ToLowerInvariant();
        var today = IndiaTime.Today();
        var balances = me.EmployeeCode is null ? [] : (await service.Balances(me.TenantId, me.EmployeeCode, today.Year)).Where(b => b.Quota > 0).ToList();
        var holidays = (await time.ListHolidays(me.TenantId)).Where(h => h.Date >= today).Take(5).ToList();
        var headcount = me.Can(Permissions.EmployeeRead) ? await people.CountEmployees(me.TenantId) : (int?)null;
        if (assistant.IsConfigured)
        {
            // Totals and dates only. Pay and personal details are never sent to the provider.
            var facts = $"Today is {today:d MMMM yyyy}. {(headcount is null ? "" : $"The workspace has {headcount} employees. ")}Next holidays: {string.Join(", ", holidays.Select(h => $"{h.Name} {h.Date:d MMMM}"))}. " +
                $"Yearly leave: {string.Join(", ", LeavePolicy.AnnualQuota.Where(x => x.Value > 0).Select(x => $"{x.Key} {x.Value:0}"))}. The person has left: {string.Join(", ", balances.Select(b => $"{b.LeaveType} {b.Balance:0.#}"))}.";
            try { return Results.Ok(new { answer = await assistant.Ask(facts, body.Question, ct), source = "ai" }); }
            catch (Exception e) when (e is HttpRequestException or System.Text.Json.JsonException or KeyNotFoundException)
            {
                log.LogError(e, "The assistant provider failed");
                return Reply.Error(502, "The assistant isn’t answering. Try again in a few minutes.");
            }
        }
        string answer;
        if (q.Contains("holiday")) answer = holidays.Count == 0 ? "There are no upcoming holidays in the calendar yet." : "Next holidays: " + string.Join(", ", holidays.Select(h => $"{h.Name} on {h.Date:d MMMM}")) + ".";
        else if (q.Contains("leave")) answer = balances.Count == 0 ? "Your sign-in isn’t linked to an employee record, so I can’t see a leave balance." : "You have " + string.Join(", ", balances.Select(b => $"{b.Balance:0.#} of {b.Quota:0.#} {b.LeaveType.ToLowerInvariant()} days")) + " left this year.";
        else if (q.Contains("payslip") || q.Contains("salary") || q.Contains("pay"))
        {
            var shared = (await payroll.ListPayrollRuns(me.TenantId)).Where(r => r.SharedAt is not null && !r.Duplicate).Select(r => r.Id).ToHashSet();
            var slip = me.EmployeeCode is null ? null : (await payroll.ListPayslipsForEmployee(me.TenantId, me.EmployeeCode)).FirstOrDefault(p => shared.Contains(p.PayrollRunId));
            answer = slip is null ? "You don’t have a payslip here yet." : $"Your latest payslip is for {PayMonth.Label(slip.Month)}: {PayrollService.Rupees(slip.Net)} after deductions.";
        }
        else if (headcount is not null && (q.Contains("headcount") || q.Contains("employees") || q.Contains("people"))) answer = $"{headcount} people work here today.";
        else answer = "I can tell you about your leave, holidays and latest payslip.";
        return Results.Ok(new { answer, source = "rules" });
    }).RequireRateLimiting(Setup.AuthLimit);
}
