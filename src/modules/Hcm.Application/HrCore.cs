using System.Globalization;
using Hcm.Domain;

namespace Hcm.Application;

public sealed record ImportRowResult(int Row, string EmployeeCode, string Status, IReadOnlyList<string> Errors, string FullName = "");
public sealed record ImportResult(bool DryRun, int TotalRows, int ValidRows, int CreatedRows,
    IReadOnlyList<ImportRowResult> Rows);

/// <summary>
/// CSV employee import: validate everything first, report per-row errors,
/// commit only valid rows. Dry-run never writes. Tenant comes from the
/// authenticated token — a CSV can never import into another tenant.
/// </summary>
public sealed class EmployeeImportService(IPeopleStore store)
{
    public const string TemplateHeader =
        "employee_code,full_name,email,department,designation,joining_date,phone,location,manager_code,employment_type,grade";
    public const string Template = TemplateHeader + "\n" +
        "EMP-001,Asha Raman,asha@company.in,Engineering,Senior Engineer,2024-04-01,9876543210,Bengaluru,,FullTime,L3\n" +
        "EMP-002,Vikram Reddy,vikram@company.in,Engineering,Engineering Manager,2023-06-15,9876543211,Bengaluru,,FullTime,L5\n";

    public async Task<ImportResult> Import(Guid tenantId, string csv, bool dryRun)
    {
        var lines = ParseCsv(csv);
        if (lines.Count == 0)
            return new ImportResult(dryRun, 0, 0, 0,
                [new ImportRowResult(0, "", "error", ["This file is empty. Download the template and try again."])]);

        var header = lines[0].Select(h => h.Trim().ToLowerInvariant()).ToList();
        string[] required = ["employee_code", "full_name", "email", "department", "designation", "joining_date"];
        var missing = required.Where(r => !header.Contains(r)).ToList();
        if (missing.Count > 0)
            return new ImportResult(dryRun, 0, 0, 0,
                [new ImportRowResult(1, "", "error", [$"These columns are missing: {string.Join(", ", missing)}"])]);

        string Cell(List<string> row, string name)
        {
            var i = header.IndexOf(name);
            return i >= 0 && i < row.Count ? row[i].Trim() : "";
        }

        var dataRows = lines.Skip(1).Where(r => r.Any(c => !string.IsNullOrWhiteSpace(c))).ToList();
        var codesInFile = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in dataRows) codesInFile.Add(Cell(r, "employee_code"));

        // One read up front instead of up to three queries for every row.
        var existing = await store.ListEmployees(tenantId);
        var existingCodes = existing.Select(e => e.EmployeeCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var takenEmails = existing.Select(e => e.Email).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var results = new List<ImportRowResult>();
        var toCreate = new List<Employee>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var idx = 0; idx < dataRows.Count; idx++)
        {
            var row = dataRows[idx];
            var errors = new List<string>();
            var code = Cell(row, "employee_code");
            var name = Cell(row, "full_name");
            var email = Cell(row, "email").ToLowerInvariant();
            var dept = Cell(row, "department");
            var designation = Cell(row, "designation");
            var manager = Cell(row, "manager_code");

            if (code == "") errors.Add("Employee code is missing");
            else if (!seen.Add(code)) errors.Add($"{code} appears twice in this file");
            else if (existingCodes.Contains(code)) errors.Add($"{code} already belongs to {existing.First(e => e.EmployeeCode.Equals(code, StringComparison.OrdinalIgnoreCase)).FullName}");
            if (name == "") errors.Add("Name is missing");
            if (email == "") errors.Add("Email address is missing");
            else if (!Checks.IsEmail(email)) errors.Add($"Email isn’t a real address: {email}");
            else if (!takenEmails.Add(email)) errors.Add($"{email} is already used");
            if (dept == "") errors.Add("Department is missing");
            if (designation == "") errors.Add("Job title is missing");
            if (!TryParseDate(Cell(row, "joining_date"), out var joining))
                errors.Add($"Joining date isn’t a real date: {Cell(row, "joining_date")}");
            if (manager != "" && manager.Equals(code, StringComparison.OrdinalIgnoreCase))
                errors.Add("Someone can’t be their own manager");
            else if (manager != "" && !codesInFile.Contains(manager)
                     && !existingCodes.Contains(manager))
                errors.Add($"Manager {manager} isn’t in this file or your workspace");

            if (errors.Count == 0)
            {
                toCreate.Add(new Employee(Guid.NewGuid(), tenantId, code, name, email, dept, designation, joining,
                    Phone: Cell(row, "phone"), Location: Cell(row, "location"),
                    ManagerEmployeeCode: manager == "" ? null : manager,
                    EmploymentType: Cell(row, "employment_type") is { Length: > 0 } t ? t : "FullTime",
                    Grade: Cell(row, "grade")));
                results.Add(new ImportRowResult(idx + 2, code, dryRun ? "valid" : "created", [], name));
            }
            else results.Add(new ImportRowResult(idx + 2, code, "error", errors, name));
        }

        if (!dryRun && toCreate.Count > 0)
        {
            await store.AddEmployees(tenantId, toCreate);
            foreach (var d in toCreate.Select(e => e.Department).Distinct(StringComparer.OrdinalIgnoreCase)) await store.EnsureDepartment(tenantId, d);
            foreach (var l in toCreate.Select(e => e.Location).Where(l => l != "").Distinct(StringComparer.OrdinalIgnoreCase)) await store.EnsureLocation(tenantId, l);
        }
        return new ImportResult(dryRun, dataRows.Count, toCreate.Count, dryRun ? 0 : toCreate.Count, results);
    }

    private static bool TryParseDate(string value, out DateOnly date) =>
        DateOnly.TryParseExact(value, ["yyyy-MM-dd", "dd-MM-yyyy", "dd/MM/yyyy"],
            CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    /// <summary>Minimal RFC-4180 parser: quoted fields, embedded commas/newlines.</summary>
    public static List<List<string>> ParseCsv(string csv)
    {
        var rows = new List<List<string>>();
        var row = new List<string>(); var field = new System.Text.StringBuilder(); var quoted = false;
        for (var i = 0; i < csv.Length; i++)
        {
            var c = csv[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < csv.Length && csv[i + 1] == '"') { field.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else field.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == ',') { row.Add(field.ToString()); field.Clear(); }
            else if (c == '\n' || c == '\r')
            {
                if (c == '\r' && i + 1 < csv.Length && csv[i + 1] == '\n') i++;
                row.Add(field.ToString()); field.Clear(); rows.Add(row); row = [];
            }
            else field.Append(c);
        }
        if (field.Length > 0 || row.Count > 0) { row.Add(field.ToString()); rows.Add(row); }
        return rows;
    }
}
