using System.Text.Json;
using Hcm.Domain;

namespace Hcm.Application;

/// <summary>
/// Moves a month from preview to paid: fix items, send, a second person approves, pay, share payslips.
/// Every step checks the status in the store, so a double click or two people cannot repeat one.
/// </summary>
public sealed class PayrollFlow(PayrollService payroll, IPayrollStore store, IPeopleStore people, IUserStore users,
    ITenantStore tenants, IAuditStore audit, Notifier notifier)
{
    public async Task<PayrollRun> Prepare(Actor me, string? month)
    {
        if (!PayMonth.TryParse(month, out var first)) throw Rule.Invalid("Choose a month, like 2026-12.", "month");
        var today = IndiaTime.Today();
        var latest = new DateOnly(today.Year, today.Month, 1).AddMonths(1);
        if (first > latest) throw Rule.Invalid($"You can prepare payroll up to {PayMonth.Label(PayMonth.Of(latest))}.", "month");
        var later = (await store.ListPayrollRuns(me.TenantId)).Where(r => !r.Duplicate && r.Status != PayrollStatus.Preview && string.CompareOrdinal(r.Month, month) > 0).MinBy(r => r.Month);
        if (later is not null)
            throw Rule.Conflict($"{PayMonth.Label(later.Month)} payroll is already {PayrollService.Describe(later.Status)}, so an earlier month can’t be run now.");
        var isNew = await store.FindPayrollRunForMonth(me.TenantId, month!) is null;
        var run = await payroll.Prepare(me.TenantId, month!, me.UserId, me.FullName);
        if (isNew)
            await audit.AddAudit(me.Audit("payroll.prepared", "PayrollRun", run.Id.ToString(), $"{PayMonth.Label(run.Month)} payroll started", $"{run.EmployeeCount} people"));
        return run;
    }

    public async Task<PayrollRun> Find(Actor me, Guid id) => await store.FindPayrollRun(me.TenantId, id) ?? throw Rule.NotFound();

    private async Task<PayrollRun> Find(Actor me, Guid id, string status)
    {
        var run = await Find(me, id);
        if (run.Duplicate) throw Rule.Conflict($"This is an extra run for {PayMonth.Label(run.Month)}. Only the first one counts, so nothing more can be done with it.");
        return run.Status == status ? run
            : throw Rule.Conflict($"{PayMonth.Label(run.Month)} payroll is {PayrollService.Describe(run.Status)}, so this step no longer applies.");
    }

    /// <summary>Records what to do about one item to fix, then recalculates. A null action undoes it.</summary>
    public async Task<PayrollRun> Decide(Actor me, Guid id, string? key, string? action)
    {
        var run = await Find(me, id, PayrollStatus.Preview);
        var issue = (await payroll.Issues(run, await store.ListPayslips(me.TenantId, id))).FirstOrDefault(i => i.Key == key)
            ?? throw Rule.NotFound("This item is already fixed. Refresh to see the latest.");
        if (action is not null && issue.Options.All(o => o.Action != action)) throw Rule.Invalid("Choose one of the options shown.", "action");
        var decisions = new Dictionary<string, string>(run.Decisions);
        if (action is null) decisions.Remove(issue.Key); else decisions[issue.Key] = action;
        var updated = await payroll.Prepare(me.TenantId, run.Month, me.UserId, me.FullName, decisions);
        await audit.AddAudit(me.Audit("payroll.decision", "PayrollRun", id.ToString(), issue.Title,
            action is null ? "Decision undone" : issue.Options.First(o => o.Action == action).Label));
        if (issue.Kind == "bank" && action == "hold" && await people.FindEmployeeByCode(me.TenantId, issue.EmployeeCodes[0]) is { } person)
            await notifier.Tell(me.TenantId, person.Email, "Add your bank account", "Your salary can’t be paid until you add a bank account. Open My pay to add it.");
        return updated;
    }

    /// <summary>Who could approve this, apart from the person asking.</summary>
    public async Task<IReadOnlyList<User>> Approvers(Actor me, string permission = Permissions.PayrollApprove)
    {
        var allowSelf = !(await tenants.GetSettings(me.TenantId)).SecondApproverForPayroll;
        return (await users.ListUsers(me.TenantId)).Where(u => u.Status == UserStatus.Active && Roles.Has(u.Roles, permission) && (allowSelf || u.Id != me.UserId)).ToList();
    }

    public async Task<PayrollRun> Submit(Actor me, Guid id)
    {
        var seen = await Find(me, id, PayrollStatus.Preview);
        // Recalculate first: what is approved must match today's salaries, leave and bank details.
        var run = await payroll.Prepare(me.TenantId, seen.Month, me.UserId, me.FullName);
        if (run.TotalNet != seen.TotalNet || run.EmployeeCount != seen.EmployeeCount)
            throw Rule.Conflict("Something changed since you opened this payroll. We’ve updated the figures. Check them and send again.");
        var slips = await store.ListPayslips(me.TenantId, id);
        var open = (await payroll.Issues(run, slips)).Count(i => i.Decision is null);
        if (open > 0) throw Rule.Conflict($"Fix {open} {(open == 1 ? "item" : "items")} first.");
        var approvers = await Approvers(me);
        if (approvers.Count == 0)
            throw Rule.Conflict("Nobody else can approve payroll yet. Invite another workspace owner in Settings first.");
        return await Move(run with { Status = PayrollStatus.PendingApproval, SubmittedAt = DateTimeOffset.UtcNow, SentBackNote = "" }, PayrollStatus.Preview, new(
            me.Audit("payroll.submitted", "PayrollRun", id.ToString(), $"{PayMonth.Label(run.Month)} payroll sent for approval", Totals(run)),
            approvers.Select(a => Notifier.Message(me.TenantId, a.Email, $"Approve {PayMonth.Label(run.Month)} payroll", $"{me.FullName} sent it to you. {Totals(run)}.")).ToList(),
            Claims(slips)));
    }

    public async Task<PayrollRun> SendBack(Actor me, Guid id, string? note)
    {
        var run = await Find(me, id, PayrollStatus.PendingApproval);
        new Checks().Required(note, "note", "Say what needs to change.", 500).ThrowIfFailed();
        // The person who sent it may also take it back.
        if (!me.Can(Permissions.PayrollApprove) && run.PreparedBy != me.UserId) throw Rule.Forbidden("Only an approver can send this back.");
        return await Move(run with { Status = PayrollStatus.Preview, SubmittedAt = null, SentBackNote = note!.Trim() }, PayrollStatus.PendingApproval, new(
            me.Audit("payroll.sentback", "PayrollRun", id.ToString(), $"{PayMonth.Label(run.Month)} payroll sent back", note.Trim()),
            await ToPreparer(run, $"{PayMonth.Label(run.Month)} payroll was sent back", note.Trim()), Claims(await store.ListPayslips(me.TenantId, id))));
    }

    public async Task<PayrollRun> Approve(Actor me, Guid id)
    {
        var run = await Find(me, id, PayrollStatus.PendingApproval);
        if (run.PreparedBy == me.UserId && (await tenants.GetSettings(me.TenantId)).SecondApproverForPayroll)
            throw Rule.Forbidden("You prepared this payroll, so someone else has to approve it.");
        return await Move(run with { Status = PayrollStatus.Approved, ApprovedBy = me.UserId, ApprovedByName = me.FullName, ApprovedAt = DateTimeOffset.UtcNow },
            PayrollStatus.PendingApproval, new(
                me.Audit("payroll.approved", "PayrollRun", id.ToString(), $"{PayMonth.Label(run.Month)} payroll approved", Totals(run)),
                await ToPreparer(run, $"{PayMonth.Label(run.Month)} payroll is approved", $"{me.FullName} approved it. You can download the bank file.")));
    }

    public async Task<PayrollRun> MarkPaid(Actor me, Guid id)
    {
        var run = await Find(me, id, PayrollStatus.Approved);
        return await Move(run with { Status = PayrollStatus.Paid, PaidAt = DateTimeOffset.UtcNow }, PayrollStatus.Approved, new(
            me.Audit("payroll.paid", "PayrollRun", id.ToString(), $"{PayMonth.Label(run.Month)} salaries marked as paid", Totals(run)),
            Claims: Claims(await store.ListPayslips(me.TenantId, id))));
    }

    public async Task<PayrollRun> Share(Actor me, Guid id)
    {
        var run = await Find(me, id, PayrollStatus.Paid);
        if (run.SharedAt is not null) throw Rule.Conflict("These payslips are already shared.");
        var emails = (await people.ListEmployees(me.TenantId)).ToDictionary(e => e.EmployeeCode, e => e.Email, StringComparer.OrdinalIgnoreCase);
        var slips = await store.ListPayslips(me.TenantId, id);
        return await Move(run with { SharedAt = DateTimeOffset.UtcNow }, PayrollStatus.Paid, new(
            me.Audit("payroll.shared", "PayrollRun", id.ToString(), $"{PayMonth.Label(run.Month)} payslips shared", $"{slips.Count} people"),
            slips.Where(s => emails.ContainsKey(s.EmployeeCode)).Select(s => Notifier.Message(me.TenantId, emails[s.EmployeeCode],
                $"Your {PayMonth.Label(run.Month)} payslip is ready", "Open My pay to see it.")).ToList()));
    }

    public async Task Discard(Actor me, Guid id)
    {
        var run = await Find(me, id, PayrollStatus.Preview);
        if (!await store.DeletePayrollPreview(me.TenantId, id)) throw Changed();
        await audit.AddAudit(me.Audit("payroll.discarded", "PayrollRun", id.ToString(), $"{PayMonth.Label(run.Month)} payroll draft discarded"));
    }

    private async Task<PayrollRun> Move(PayrollRun run, string expected, PayrollSideEffects effects) =>
        await store.MovePayrollRun(run, expected, effects) ? run : throw Changed();
    private static RuleException Changed() => Rule.Conflict("Someone else just changed this payroll. Refresh to see the latest.");
    private static List<Guid> Claims(IEnumerable<Payslip> slips) => slips.SelectMany(s => s.Detail.ReimbursedClaims).ToList();
    private static string Totals(PayrollRun run) => $"{run.EmployeeCount} {(run.EmployeeCount == 1 ? "person" : "people")}, {PayrollService.Rupees(run.TotalNet)} net";
    private async Task<IReadOnlyList<Notification>> ToPreparer(PayrollRun run, string subject, string body) =>
        run.PreparedBy is { } by && await users.FindUserById(run.TenantId, by) is { } user ? [Notifier.Message(run.TenantId, user.Email, subject, body)] : [];
}

/// <summary>Bank and statutory numbers as typed. A null value leaves that number as it is.</summary>
public sealed record PayDetailsInput(string? BankName, string? Ifsc, string? AccountNumber, string? Pan, string? Uan, string? EsiNumber);
public sealed record ChangeResult(bool Applied, ChangeRequest? Request);

/// <summary>Changes that need a second person: salaries, bank and identity numbers, and tax rules.</summary>
public sealed class ChangeService(IPayrollStore store, IPeopleStore people, ITenantStore tenants, IAuditStore audit,
    IUserStore users, ISecretBox secrets, PayrollService payroll, Notifier notifier)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string ApproverPermission(string kind) => kind switch
    {
        ChangeKind.TaxRules => Permissions.TaxManage,
        ChangeKind.Salary => Permissions.PayrollApprove,
        _ => Permissions.PayDetailsManage,
    };

    // ---- Salary ----
    public async Task<ChangeResult> ReviseSalary(Actor me, SalaryAssignment draft)
    {
        var person = await people.FindEmployeeByCode(me.TenantId, draft.EmployeeCode) ?? throw Rule.NotFound("We couldn’t find that person.");
        if (me.Is(person.EmployeeCode)) throw Rule.Forbidden("Someone else has to change your own salary.");
        var history = await store.ListSalaries(me.TenantId, person.EmployeeCode);
        var first = history.Count == 0;
        var rules = await store.GetTaxRules(me.TenantId);
        draft = draft with
        {
            Id = Guid.NewGuid(), TenantId = me.TenantId, EmployeeCode = person.EmployeeCode, CreatedAt = DateTimeOffset.UtcNow, ApprovedByName = "",
            EffectiveFrom = draft.EffectiveFrom != default ? draft.EffectiveFrom : first ? person.JoiningDate : new DateOnly(IndiaTime.Today().Year, IndiaTime.Today().Month, 1),
            Reason = first ? "Joined" : draft.Reason is "" or "Joined" ? "Yearly review" : draft.Reason,
        };
        new Checks().Money(draft.MonthlyBasic, "monthlyBasic").Money(draft.MonthlyHra, "monthlyHra").Money(draft.MonthlyAllowances, "monthlyAllowances")
            .Money(draft.AnnualDeductions, "annualDeductions")
            .That(draft.MonthlyGross > 0, "monthlyBasic", "Enter the monthly pay.")
            .OneOf(draft.Regime, SalaryRules.Regimes, "regime", "Tax regime")
            .OneOf(draft.State, rules.States.ToArray(), "state", "State")
            .OneOf(draft.Reason, SalaryRules.Reasons, "reason", "Reason")
            .That(draft.EffectiveFrom >= person.JoiningDate, "effectiveFrom", $"{person.FullName} joined on {person.JoiningDate:d MMMM yyyy}. Start on or after that.")
            .ThrowIfFailed();
        await CheckSalaryMonthIsOpen(me.TenantId, draft.EffectiveFrom);
        var pending = (await store.ListChangeRequests(me.TenantId, RequestStatus.Pending)).Any(c => c.Kind == ChangeKind.Salary && Same(c.Subject, person.EmployeeCode));
        if (pending) throw Rule.Conflict($"A salary change for {person.FullName} is already waiting for approval.");

        var current = SalaryAssignment.InForce(history, draft.EffectiveFrom);
        var detail = $"{(current is null ? "" : $"{PayrollService.Rupees(current.MonthlyGross)} to ")}{PayrollService.Rupees(draft.MonthlyGross)} a month from {draft.EffectiveFrom:d MMMM yyyy}";
        // A first salary changes nothing already paid, and payroll itself still needs a second approval.
        if (first || !(await tenants.GetSettings(me.TenantId)).SecondApproverForPayroll)
        {
            await store.AddSalary(draft with { ApprovedByName = me.FullName });
            await audit.AddAudit(me.Audit(first ? "salary.set" : "salary.changed", "Salary", person.EmployeeCode, $"Salary {(first ? "set" : "changed")} for {person.FullName}", detail));
            return new(true, null);
        }
        return await Ask(me, ChangeKind.Salary, person.EmployeeCode, $"Salary change for {person.FullName}", $"{detail}. {draft.Reason}.", JsonSerializer.Serialize(draft, Json));
    }

    private async Task CheckSalaryMonthIsOpen(Guid tenantId, DateOnly from)
    {
        if (await payroll.LockedRunCovering(tenantId, from, DateOnly.MaxValue) is { } run)
            throw Rule.Conflict($"{PayMonth.Label(run.Month)} payroll is already {PayrollService.Describe(run.Status)}. Start this on or after {PayMonth.LastDay(run.Month).AddDays(1):d MMMM yyyy}.");
    }

    // ---- Bank account, PAN, UAN and ESI ----
    public async Task<ChangeResult> ChangePayDetails(Actor me, string employeeCode, PayDetailsInput input)
    {
        var person = await people.FindEmployeeByCode(me.TenantId, employeeCode) ?? throw Rule.NotFound("We couldn’t find that person.");
        var account = Clean(input.AccountNumber); var ifsc = Clean(input.Ifsc); var pan = Clean(input.Pan); var uan = Clean(input.Uan); var esi = Clean(input.EsiNumber);
        new Checks()
            .That(account is null || Checks.IsAccountNumber(account), "accountNumber", "An account number has 9 to 18 digits.")
            .That((account is null) == (ifsc is null), account is null ? "accountNumber" : "ifsc", "Enter the account number and IFSC together.")
            .That(ifsc is null || Checks.IsIfsc(ifsc), "ifsc", "An IFSC looks like HDFC0001234.")
            .That(pan is null || Checks.IsPan(pan), "pan", "A PAN looks like ABCDE1234F.")
            .That(uan is null || Checks.IsUan(uan), "uan", "A UAN has 12 digits.")
            .That(esi is null || Checks.IsEsiNumber(esi), "esiNumber", "An ESI number has 10 digits.")
            .Optional(input.BankName, "bankName", 80)
            .That(account is not null || pan is not null || uan is not null || esi is not null, "accountNumber", "Enter at least one number.").ThrowIfFailed();
        var now = await people.FindPayDetails(me.TenantId, person.EmployeeCode) ?? new PayDetails(Guid.NewGuid(), me.TenantId, person.EmployeeCode);
        var next = now with { UpdatedAt = DateTimeOffset.UtcNow };
        var changed = new List<string>(); var replaces = false;
        void Note(string label, string value, string oldLast4)
        {
            changed.Add($"{label} ending {Masking.Last4(value)}{(oldLast4 == "" ? "" : $" instead of {oldLast4}")}");
            replaces |= oldLast4 != "";
        }
        if (account is not null)
        {
            next = next with { BankName = input.BankName?.Trim() ?? "", Ifsc = ifsc!, AccountCipher = secrets.Protect(account), AccountLast4 = Masking.Last4(account), AccountFingerprint = secrets.Fingerprint(ifsc + account) };
            Note("Bank account", account, now.AccountLast4);
        }
        if (pan is not null) { next = next with { PanCipher = secrets.Protect(pan), PanLast4 = Masking.Last4(pan) }; Note("PAN", pan, now.PanLast4); }
        if (uan is not null) { next = next with { UanCipher = secrets.Protect(uan), UanLast4 = Masking.Last4(uan) }; Note("UAN", uan, now.UanLast4); }
        if (esi is not null) { next = next with { EsiCipher = secrets.Protect(esi), EsiLast4 = Masking.Last4(esi) }; Note("ESI number", esi, now.EsiLast4); }

        var detail = string.Join(", ", changed);
        if (!replaces || !(await tenants.GetSettings(me.TenantId)).SecondApproverForBankChanges)
        {
            await people.SavePayDetails(next);
            await audit.AddAudit(me.Audit("paydetails.changed", "PayDetails", person.EmployeeCode, $"Pay details {(replaces ? "changed" : "added")} for {person.FullName}", detail));
            return new(true, null);
        }
        if ((await store.ListChangeRequests(me.TenantId, RequestStatus.Pending)).Any(c => c.Kind == ChangeKind.PayDetails && Same(c.Subject, person.EmployeeCode)))
            throw Rule.Conflict($"A change to {person.FullName}’s pay details is already waiting for approval.");
        // The payload holds encrypted numbers only.
        return await Ask(me, ChangeKind.PayDetails, person.EmployeeCode, $"Pay details for {person.FullName}", detail, JsonSerializer.Serialize(next, Json));
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : Masking.Compact(value);
    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    // ---- Tax rules ----
    public async Task<TaxRuleSet> PublishTaxRules(Actor me, TaxRuleSet rules, string? publishedBy = null)
    {
        Checks.TaxRules(rules).ThrowIfFailed();
        var versions = await store.ListTaxRules(me.TenantId);
        if (rules.EffectiveFrom < versions[^1].EffectiveFrom)
            throw Rule.Invalid($"Start on or after {versions[^1].EffectiveFrom:d MMMM yyyy}, when version {versions[^1].Version} starts.", "effectiveFrom");
        if (await payroll.LockedRunCovering(me.TenantId, rules.EffectiveFrom, DateOnly.MaxValue) is { } run)
            throw Rule.Conflict($"{PayMonth.Label(run.Month)} payroll is already {PayrollService.Describe(run.Status)}. Start these rules on or after {PayMonth.LastDay(run.Month).AddDays(1):d MMMM yyyy}.");
        var published = rules with
        {
            Version = versions[^1].Version + 1, PublishedByName = publishedBy ?? me.FullName, ApprovedByName = me.FullName, PublishedAt = DateTimeOffset.UtcNow,
            Summary = string.IsNullOrWhiteSpace(rules.Summary) ? "Rules changed" : rules.Summary.Trim(),
        };
        await store.SaveTaxRules(me.TenantId, published);
        await audit.AddAudit(me.Audit("tax.published", "TaxRuleSet", published.Version.ToString(), $"Tax rules version {published.Version} published", published.Summary));
        return published;
    }

    public async Task<ChangeResult> ProposeTaxRules(Actor me, TaxRuleSet rules)
    {
        Checks.TaxRules(rules).Required(rules.Summary, "summary", "Say what changes in one line.").ThrowIfFailed();
        if ((await store.ListChangeRequests(me.TenantId, RequestStatus.Pending)).Any(c => c.Kind == ChangeKind.TaxRules))
            throw Rule.Conflict("Another tax rule change is already waiting for approval.");
        return await Ask(me, ChangeKind.TaxRules, rules.FinancialYear, rules.Summary.Trim(), $"Starts on {rules.EffectiveFrom:d MMMM yyyy}", JsonSerializer.Serialize(rules, Json));
    }

    // ---- Asking and deciding ----
    private async Task<ChangeResult> Ask(Actor me, string kind, string subject, string title, string detail, string payload)
    {
        var approvers = (await users.ListUsers(me.TenantId)).Where(u => u.Status == UserStatus.Active && u.Id != me.UserId
            && Roles.Has(u.Roles, ApproverPermission(kind)) && !Same(u.EmployeeCode ?? "", subject)).ToList();
        if (approvers.Count == 0) throw Rule.Conflict("Nobody else can approve this yet. Invite another workspace owner in Settings first.");
        var item = new ChangeRequest(Guid.NewGuid(), me.TenantId, kind, subject, title, detail, payload, me.UserId, me.FullName, DateTimeOffset.UtcNow, RequestStatus.Pending);
        await store.AddChangeRequest(item);
        await audit.AddAudit(me.Audit($"{Prefix(kind)}.requested", kind, item.Id.ToString(), $"{title}: approval asked", detail));
        foreach (var a in approvers) await notifier.Tell(me.TenantId, a.Email, $"{me.FullName} needs your approval", $"{title}. {detail}");
        return new(false, item);
    }

    private static string Prefix(string kind) => kind switch { ChangeKind.Salary => "salary", ChangeKind.TaxRules => "tax", _ => "paydetails" };

    /// <summary>Why this person cannot decide a change, or null when they can.</summary>
    public static string? WhyNot(Actor me, ChangeRequest item) =>
        !me.Can(ApproverPermission(item.Kind)) ? "Your role can’t approve this."
        : item.RequestedBy == me.UserId ? "You asked for this, so someone else has to approve it."
        : me.Is(item.Subject) ? "Someone else has to approve a change to your own details." : null;

    public async Task<ChangeRequest> Decide(Actor me, Guid id, string? decision, string? note)
    {
        Team.MustBeDecision(decision);
        var item = await store.FindChangeRequest(me.TenantId, id) ?? throw Rule.NotFound();
        if (WhyNot(me, item) is { } reason) throw Rule.Forbidden(reason);
        if (item.Status != RequestStatus.Pending) throw Rule.Conflict($"This request is already {item.Status.ToLowerInvariant()}.");
        var salary = item.Kind == ChangeKind.Salary ? JsonSerializer.Deserialize<SalaryAssignment>(item.Payload, Json)! : null;
        if (decision == RequestStatus.Approved && salary is not null) await CheckSalaryMonthIsOpen(me.TenantId, salary.EffectiveFrom);
        var decided = item with { Status = decision!, DecidedBy = me.UserId, DecidedByName = me.FullName, DecidedAt = DateTimeOffset.UtcNow, Note = TimeService.Note(note) };
        if (decision == RequestStatus.Approved && item.Kind == ChangeKind.TaxRules)
            await PublishTaxRules(me, JsonSerializer.Deserialize<TaxRuleSet>(item.Payload, Json)!, item.RequestedByName);
        if (!await store.DecideChangeRequest(decided)) throw Rule.Conflict("Someone else just decided this.");
        if (decision == RequestStatus.Approved && salary is not null) await store.AddSalary(salary with { ApprovedByName = me.FullName, CreatedAt = DateTimeOffset.UtcNow });
        if (decision == RequestStatus.Approved && item.Kind == ChangeKind.PayDetails)
            await people.SavePayDetails(JsonSerializer.Deserialize<PayDetails>(item.Payload, Json)! with { UpdatedAt = DateTimeOffset.UtcNow });
        await audit.AddAudit(me.Audit($"{Prefix(item.Kind)}.{decision!.ToLowerInvariant()}", item.Kind, id.ToString(), $"{item.Title}: {TimeService.Word(decision!)}", item.Detail));
        if (await users.FindUserById(me.TenantId, item.RequestedBy) is { } asker)
            await notifier.Tell(me.TenantId, asker.Email, $"{item.Title}: {TimeService.Word(decision!)}", decided.Note == "" ? item.Detail : decided.Note);
        return decided;
    }

    /// <summary>The person who asked can take a request back while it is waiting.</summary>
    public async Task<ChangeRequest> Withdraw(Actor me, Guid id)
    {
        var item = await store.FindChangeRequest(me.TenantId, id);
        if (item is null || item.RequestedBy != me.UserId) throw Rule.NotFound();
        var updated = item with { Status = RequestStatus.Cancelled, DecidedAt = DateTimeOffset.UtcNow };
        return await store.DecideChangeRequest(updated) ? updated : throw Rule.Conflict("This request is already decided.");
    }

    public static TaxRuleSet? ProposedRules(ChangeRequest item) => item.Kind == ChangeKind.TaxRules ? JsonSerializer.Deserialize<TaxRuleSet>(item.Payload, Json) : null;
}
