using System.Text.RegularExpressions;
using Hcm.Domain;

namespace Hcm.Application;

public enum RuleKind { Invalid, Forbidden, NotFound, Conflict }

/// <summary>
/// A request the business rules refuse. The message is shown to the person as it is, so it says what
/// happened and what to do. The API turns Kind into 400, 403, 404 or 409.
/// </summary>
public sealed class RuleException(RuleKind kind, string message, IReadOnlyDictionary<string, string>? fields = null) : Exception(message)
{
    public RuleKind Kind => kind;
    /// <summary>Messages by form field, so the screen can show each one beside its field.</summary>
    public IReadOnlyDictionary<string, string>? Fields => fields;
}

public static class Rule
{
    public static RuleException Invalid(string message, string? field = null) =>
        new(RuleKind.Invalid, message, field is null ? null : new Dictionary<string, string> { [field] = message });
    public static RuleException Forbidden(string message) => new(RuleKind.Forbidden, message);
    /// <summary>Also the answer for something that belongs to another workspace, so its existence is not given away.</summary>
    public static RuleException NotFound(string message = "We couldn’t find that. It may have been removed.") => new(RuleKind.NotFound, message);
    public static RuleException Conflict(string message) => new(RuleKind.Conflict, message);
}

/// <summary>
/// Collects what is wrong with a request, by field, in words that say how to fix it.
/// Null-safe: a missing JSON value never throws.
/// </summary>
public sealed partial class Checks
{
    private readonly Dictionary<string, string> _errors = [];
    public IReadOnlyDictionary<string, string> Errors => _errors;
    public bool Failed => _errors.Count > 0;
    public void ThrowIfFailed()
    {
        if (Failed) throw new RuleException(RuleKind.Invalid, _errors.Values.First(), _errors);
    }

    public Checks That(bool ok, string field, string message)
    {
        if (!ok) _errors.TryAdd(field, message);
        return this;
    }
    public Checks Required(string? value, string field, string message, int max = 200) =>
        That(!string.IsNullOrWhiteSpace(value), field, message)
            .That((value?.Length ?? 0) <= max, field, $"Keep this under {max} characters.");
    public Checks Optional(string? value, string field, int max = 500) =>
        That((value?.Length ?? 0) <= max, field, $"Keep this under {max} characters.");
    public Checks Email(string? value, string field = "email") =>
        That(IsEmail(value), field, "Enter an email address like name@company.in.");
    public Checks OneOf(string? value, string[] allowed, string field, string label) =>
        That(value is not null && allowed.Contains(value), field, $"{label} must be one of: {string.Join(", ", allowed)}.");
    public Checks Money(decimal value, string field, decimal max = 100_000_000m) =>
        That(value >= 0, field, "Enter an amount of zero or more.")
            .That(value <= max, field, "This amount is too large. Check the number of digits.");

    public static bool IsEmail(string? value) => value is { Length: <= 254 } && EmailPattern().IsMatch(value.Trim());
    public static bool IsIfsc(string? value) => value is not null && IfscPattern().IsMatch(value);
    public static bool IsPan(string? value) => value is not null && PanPattern().IsMatch(value);
    public static bool IsAccountNumber(string? value) => value is not null && AccountPattern().IsMatch(value);
    public static bool IsUan(string? value) => value is { Length: 12 } && value.All(char.IsAsciiDigit);
    public static bool IsEsiNumber(string? value) => value is { Length: 10 or 17 } && value.All(char.IsAsciiDigit);

    [GeneratedRegex(@"^[^@\s]+@[^@\s.]+(\.[^@\s.]+)+$")] private static partial Regex EmailPattern();
    [GeneratedRegex("^[A-Z]{4}0[A-Z0-9]{6}$")] private static partial Regex IfscPattern();
    [GeneratedRegex("^[A-Z]{5}[0-9]{4}[A-Z]$")] private static partial Regex PanPattern();
    [GeneratedRegex("^[0-9]{9,18}$")] private static partial Regex AccountPattern();

    /// <summary>Refuses tax rules that could not be right, such as a negative rate or a gap between slabs.</summary>
    public static Checks TaxRules(TaxRuleSet r)
    {
        var c = new Checks();
        void Percent(decimal v, string field, string label) =>
            c.That(v is >= 0 and <= 100, field, $"{label} must be between 0 and 100%.");
        void Amount(decimal v, string field, string label) =>
            c.That(v is >= 0 and <= 1_000_000_000, field, $"{label} must be zero or more.");

        c.That(r.FinancialYear is not null && Regex.IsMatch(r.FinancialYear, @"^\d{4}-\d{2}$"), "financialYear", "Write the tax year like 2026-27.");
        c.That(r.EffectiveFrom >= new DateOnly(2000, 1, 1), "effectiveFrom", "Choose the date these rules start.");
        Slabs(c, r.NewRegimeSlabs, "newRegimeSlabs", "New regime slabs");
        Slabs(c, r.OldRegimeSlabs, "oldRegimeSlabs", "Old regime slabs");
        Amount(r.NewStandardDeduction, "newStandardDeduction", "Standard deduction");
        Amount(r.OldStandardDeduction, "oldStandardDeduction", "Standard deduction");
        Amount(r.NewRebateLimit, "newRebateLimit", "Rebate limit");
        Amount(r.NewRebateMax, "newRebateMax", "Largest rebate");
        Amount(r.OldRebateLimit, "oldRebateLimit", "Rebate limit");
        Amount(r.OldRebateMax, "oldRebateMax", "Largest rebate");
        Percent(r.CessPercent, "cessPercent", "Cess");
        Percent(r.PfRatePercent, "pfRatePercent", "PF rate");
        Percent(r.PfEmployerRatePercent, "pfEmployerRatePercent", "Employer PF rate");
        Percent(r.EpsRatePercent, "epsRatePercent", "Pension rate");
        c.That(r.EpsRatePercent <= r.PfEmployerRatePercent, "epsRatePercent", "The pension share cannot be more than the employer’s PF share.");
        Percent(r.EsiEmployeeRatePercent, "esiEmployeeRatePercent", "ESI rate");
        Percent(r.EsiEmployerRatePercent, "esiEmployerRatePercent", "Employer ESI rate");
        Percent(r.GratuityPercent, "gratuityPercent", "Gratuity");
        Amount(r.PfWageCeiling, "pfWageCeiling", "PF wage ceiling");
        Amount(r.EsiWageThreshold, "esiWageThreshold", "ESI wage limit");
        Surcharge(c, r.NewSurcharge, "newSurcharge");
        Surcharge(c, r.OldSurcharge, "oldSurcharge");
        c.That(r.ProfessionalTaxMonthlyByState is not null, "professionalTaxMonthlyByState", "Professional tax amounts are missing.");
        foreach (var (state, slabs) in r.ProfessionalTaxSlabs ?? new Dictionary<string, IReadOnlyList<ProfessionalTaxSlab>>())
        {
            c.That(slabs is not null, "professionalTaxSlabs", $"The {state} slabs are missing. Send an empty list for none.");
            decimal? last = null;
            foreach (var s in slabs ?? [])
            {
                c.That(s.FromGross >= 0 && (last is null || s.FromGross > last), "professionalTaxSlabs", $"Put the {state} slabs in rising order.");
                // Article 276 of the Constitution caps professional tax at ₹2,500 a person each year.
                c.That(s.Monthly >= 0 && (s.February ?? 0) >= 0 && s.Monthly * 11 + (s.February ?? s.Monthly) <= 2500,
                    "professionalTaxSlabs", $"Professional tax in {state} cannot be more than ₹2,500 a year.");
                last = s.FromGross;
            }
        }
        return c;
    }

    private static void Slabs(Checks c, IReadOnlyList<TaxSlab>? slabs, string field, string label)
    {
        if (slabs is not { Count: > 0 }) { c.That(false, field, $"{label} are missing."); return; }
        c.That(slabs[0].From == 0, field, $"{label} must start at ₹0.");
        c.That(slabs[^1].To is null, field, $"The last of the {label.ToLowerInvariant()} must have no upper limit.");
        for (var i = 0; i < slabs.Count; i++)
        {
            c.That(slabs[i].RatePercent is >= 0 and <= 100, field, "Every slab rate must be between 0 and 100%.");
            if (i == 0) continue;
            c.That(slabs[i].From == slabs[i - 1].To, field, $"{label} must not overlap or leave a gap.");
            c.That(slabs[i].RatePercent >= slabs[i - 1].RatePercent, field, $"{label} must not fall as income rises.");
        }
        c.That(slabs.All(s => s.To is null || s.To > s.From), field, $"Each of the {label.ToLowerInvariant()} must end above where it starts.");
    }

    private static void Surcharge(Checks c, IReadOnlyList<SurchargeSlab>? slabs, string field)
    {
        c.That(slabs is not null, field, "Surcharge steps are missing. Send an empty list for none.");
        for (var i = 0; i < (slabs?.Count ?? 0); i++)
            c.That(slabs![i].RatePercent is >= 0 and <= 100 && slabs[i].Above > 0 && (i == 0 || slabs[i].Above > slabs[i - 1].Above),
                field, "Surcharge steps must rise and be between 0 and 100%.");
    }
}
