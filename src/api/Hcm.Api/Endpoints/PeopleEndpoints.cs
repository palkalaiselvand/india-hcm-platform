using Hcm.Application;
using Hcm.Domain;

namespace Hcm.Api.Endpoints;

public sealed record EmployeeBody(string? EmployeeCode, string? FullName, string? Email, string? Department, string? Designation, DateOnly? JoiningDate,
    string? Phone = null, string? Location = null, string? ManagerEmployeeCode = null, string? Grade = null, string? EmploymentType = null, string? Status = null);
public sealed record StatusRequest(string? Status, DateOnly? ExitDate = null);
public sealed record NameRequest(string? Name);
public sealed record LocationRequest(string? Name, string? City, string? State);
public sealed record OnboardingRequest(string? CandidateName, string? Email, string? Department, string? Designation, DateOnly? JoiningDate);
public sealed record ChecklistRequest(string? Item, bool Done);
public sealed record JoinRequest(string? EmployeeCode);
public sealed record RevealRequest(string? Field, string? Reason);
public sealed record DocumentDecision(string? Decision);
public sealed record RemindRequest(string? EmployeeCode, string? About);

public static class PeopleEndpoints
{
    public static object View(Employee e) => new
    {
        id = e.Id, employeeCode = e.EmployeeCode, fullName = e.FullName, email = e.Email, department = e.Department, designation = e.Designation, joiningDate = e.JoiningDate,
        phone = e.Phone, location = e.Location, managerEmployeeCode = e.ManagerEmployeeCode, employmentType = e.EmploymentType, status = e.Status, grade = e.Grade, exitDate = e.ExitDate,
    };
    public static object View(EmployeeDocument d) => new { d.Id, d.EmployeeCode, d.DocType, d.MaskedNumber, d.FileName, d.Status, d.ExpiresOn, canReveal = d.NumberCipher != "" };
    public static object PayDetailsView(PayDetails? p, ChangeRequest? waiting) => new
    {
        bankName = p?.BankName ?? "", ifsc = p?.Ifsc ?? "", accountEnding = p?.AccountLast4 ?? "", panEnding = p?.PanLast4 ?? "", uanEnding = p?.UanLast4 ?? "", esiEnding = p?.EsiLast4 ?? "",
        hasBankAccount = p?.HasBankAccount ?? false, waiting = waiting is null ? null : new { waiting.Id, waiting.Detail, waiting.RequestedByName, waiting.RequestedAt },
    };

    public static void MapPeople(this RouteGroupBuilder api)
    {
        MapEmployees(api.MapGroup("/employees"));
        MapStructure(api);
        MapOnboarding(api.MapGroup("/onboarding"));
        MapDocuments(api.MapGroup("/documents"));
    }

    private static void MapEmployees(RouteGroupBuilder group)
    {
        group.MapGet("", async (string? search, string? department, string? status, int? page, int? pageSize, Actor me, IPeopleStore people, IPayrollStore payroll, ITimeStore time) =>
        {
            var (number, size) = Reply.Paging(page, pageSize);
            var result = await people.QueryEmployees(me.TenantId, new(search, department, status), number, size);
            var today = IndiaTime.Today();
            var managers = result.Items.Any(e => e.ManagerEmployeeCode is not null) ? (await people.ListEmployees(me.TenantId)).ToDictionary(e => e.EmployeeCode, e => e.FullName, StringComparer.OrdinalIgnoreCase) : [];
            var away = (await time.ListLeave(me.TenantId)).Where(l => l.Status == RequestStatus.Approved && l.From <= today && l.To >= today).Select(l => l.EmployeeCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var readiness = me.Can(Permissions.PayrollRead) || me.Can(Permissions.SalaryWrite) ? await Readiness(me.TenantId, people, payroll) : null;
            return new
            {
                items = result.Items.Select(e => new
                {
                    id = e.Id, employeeCode = e.EmployeeCode, fullName = e.FullName, email = e.Email, department = e.Department, designation = e.Designation, location = e.Location,
                    managerEmployeeCode = e.ManagerEmployeeCode, managerName = e.ManagerEmployeeCode is { } m ? managers.GetValueOrDefault(m) : null, status = e.Status, joiningDate = e.JoiningDate,
                    exitDate = e.ExitDate, phone = e.Phone, grade = e.Grade, employmentType = e.EmploymentType, onLeave = away.Contains(e.EmployeeCode), payroll = readiness?.Invoke(e),
                }),
                total = result.Total, page = number, pageSize = size,
            };
        }).Needs(Permissions.EmployeeRead);

        group.MapGet("/{id:guid}", async (Guid id, Actor me, IPeopleStore people, IUserStore users) =>
        {
            var e = await people.FindEmployee(me.TenantId, id) ?? throw Rule.NotFound();
            var manager = e.ManagerEmployeeCode is { } m ? await people.FindEmployeeByCode(me.TenantId, m) : null;
            var account = me.Can(Permissions.EmployeeWrite) ? (await users.ListUsers(me.TenantId)).FirstOrDefault(u => e.EmployeeCode.Equals(u.EmployeeCode, StringComparison.OrdinalIgnoreCase)) : null;
            return new
            {
                id = e.Id, employeeCode = e.EmployeeCode, fullName = e.FullName, email = e.Email, department = e.Department, designation = e.Designation, joiningDate = e.JoiningDate,
                phone = e.Phone, location = e.Location, managerEmployeeCode = e.ManagerEmployeeCode, managerName = manager?.FullName, managerId = manager?.Id,
                employmentType = e.EmploymentType, status = e.Status, grade = e.Grade, exitDate = e.ExitDate, signIn = account?.Status,
            };
        }).Needs(Permissions.EmployeeRead);

        group.MapPost("", async (EmployeeBody body, Actor me, IPeopleStore people, IAuditStore audit) =>
        {
            await Check(body, me.TenantId, null, people);
            if (await people.EmployeeCodeExists(me.TenantId, body.EmployeeCode!.Trim())) throw Rule.Conflict("This employee code is already used.");
            if (await people.EmployeeEmailExists(me.TenantId, body.Email!.Trim())) throw Rule.Conflict("Someone already uses this email address.");
            var e = new Employee(Guid.NewGuid(), me.TenantId, body.EmployeeCode.Trim(), body.FullName!.Trim(), body.Email.Trim().ToLowerInvariant(), body.Department?.Trim() ?? "", body.Designation?.Trim() ?? "",
                body.JoiningDate ?? IndiaTime.Today(), body.Phone?.Trim() ?? "", body.Location?.Trim() ?? "", Blank(body.ManagerEmployeeCode), body.EmploymentType ?? "FullTime",
                body.Status is { } s && EmployeeStatus.IsValid(s) && s != EmployeeStatus.Exited ? EmployeeStatus.Normalize(s) : EmployeeStatus.Active, body.Grade?.Trim() ?? "");
            await people.AddEmployee(e);
            await EnsurePlaces(e, people);
            await audit.AddAudit(me.Audit("employee.created", "Employee", e.Id.ToString(), $"{e.FullName} added", e.EmployeeCode));
            return Results.Created($"/api/v1/employees/{e.Id}", View(e));
        }).Needs(Permissions.EmployeeWrite);

        group.MapPut("/{id:guid}", async (Guid id, EmployeeBody body, Actor me, IPeopleStore people, IAuditStore audit) =>
        {
            var old = await people.FindEmployee(me.TenantId, id) ?? throw Rule.NotFound();
            await Check(body with { EmployeeCode = old.EmployeeCode, Email = body.Email ?? old.Email }, me.TenantId, old, people);
            var email = body.Email?.Trim().ToLowerInvariant() ?? old.Email;
            if (email != old.Email && await people.EmployeeEmailExists(me.TenantId, email)) throw Rule.Conflict("Someone already uses this email address.");
            // An empty manager means "nobody"; a missing one means "leave as it is".
            var e = old with
            {
                FullName = body.FullName!.Trim(), Email = email, Department = body.Department?.Trim() ?? old.Department, Designation = body.Designation?.Trim() ?? old.Designation,
                JoiningDate = body.JoiningDate ?? old.JoiningDate, Phone = body.Phone?.Trim() ?? old.Phone, Location = body.Location?.Trim() ?? old.Location,
                ManagerEmployeeCode = body.ManagerEmployeeCode is null ? old.ManagerEmployeeCode : Blank(body.ManagerEmployeeCode), Grade = body.Grade?.Trim() ?? old.Grade, EmploymentType = body.EmploymentType ?? old.EmploymentType,
            };
            if (e.ExitDate < e.JoiningDate) throw Rule.Invalid("The joining date can’t be after the last working day.", "joiningDate");
            await people.UpdateEmployee(e);
            await EnsurePlaces(e, people);
            await audit.AddAudit(me.Audit("employee.updated", "Employee", id.ToString(), $"Profile changed for {e.FullName}"));
            return View(e);
        }).Needs(Permissions.EmployeeWrite);

        group.MapPost("/{id:guid}/status", async (Guid id, StatusRequest body, Actor me, IPeopleStore people, IAuditStore audit) =>
        {
            new Checks().That(body.Status is not null && EmployeeStatus.IsValid(body.Status), "status", $"Status must be one of: {string.Join(", ", EmployeeStatus.All)}.").ThrowIfFailed();
            var old = await people.FindEmployee(me.TenantId, id) ?? throw Rule.NotFound();
            var status = EmployeeStatus.Normalize(body.Status!);
            var leaving = status is EmployeeStatus.Exited or EmployeeStatus.OnNotice;
            // Payroll pays up to this date, so nobody can be marked as left without it.
            new Checks().That(status != EmployeeStatus.Exited || body.ExitDate is not null, "exitDate", "Enter the last working day. Payroll pays up to it.")
                .That(!leaving || body.ExitDate is null || body.ExitDate >= old.JoiningDate, "exitDate", "The last working day can’t be before the joining date.").ThrowIfFailed();
            var e = old with { Status = status, ExitDate = leaving ? body.ExitDate : null };
            await people.UpdateEmployee(e);
            await audit.AddAudit(me.Audit($"employee.status.{status.ToLowerInvariant()}", "Employee", id.ToString(),
                status == EmployeeStatus.Exited ? $"{e.FullName} left" : $"Status changed for {e.FullName}", e.ExitDate is { } d ? $"Last working day {d:d MMMM yyyy}" : status));
            return View(e);
        }).Needs(Permissions.EmployeeWrite);

        group.MapGet("/{id:guid}/pay", async (Guid id, Actor me, IPeopleStore people, IPayrollStore payroll) =>
        {
            var e = await people.FindEmployee(me.TenantId, id) ?? throw Rule.NotFound();
            var history = await payroll.ListSalaries(me.TenantId, e.EmployeeCode);
            var pending = (await payroll.ListChangeRequests(me.TenantId, RequestStatus.Pending)).Where(c => c.Subject.Equals(e.EmployeeCode, StringComparison.OrdinalIgnoreCase)).ToList();
            var salaryChange = pending.FirstOrDefault(c => c.Kind == ChangeKind.Salary);
            return new
            {
                current = SalaryAssignment.InForce(history, IndiaTime.Today()) ?? history.FirstOrDefault(), history = history.OrderByDescending(s => s.EffectiveFrom).ThenByDescending(s => s.CreatedAt),
                waiting = salaryChange is null ? null : new { salaryChange.Id, salaryChange.Detail, salaryChange.RequestedByName },
                payDetails = PayDetailsView(await people.FindPayDetails(me.TenantId, e.EmployeeCode), pending.FirstOrDefault(c => c.Kind == ChangeKind.PayDetails)),
                rules = await payroll.GetTaxRules(me.TenantId) is { } r ? new { states = r.States } : null,
            };
        }).Needs(Permissions.SalaryWrite, Permissions.PayrollRead);

        group.MapPut("/{id:guid}/pay-details", async (Guid id, PayDetailsInput body, Actor me, IPeopleStore people, ChangeService changes) =>
        {
            var e = await people.FindEmployee(me.TenantId, id) ?? throw Rule.NotFound();
            return MeEndpoints.ChangeView(await changes.ChangePayDetails(me, e.EmployeeCode, body));
        }).Needs(Permissions.PayDetailsManage);

        group.MapPost("/{id:guid}/pay-details/reveal", async (Guid id, RevealRequest body, Actor me, IPeopleStore people, ISecretBox secrets, IAuditStore audit) =>
        {
            var e = await people.FindEmployee(me.TenantId, id) ?? throw Rule.NotFound();
            new Checks().Required(body.Reason, "reason", "Say why you need to see it.").ThrowIfFailed();
            var p = await people.FindPayDetails(me.TenantId, e.EmployeeCode);
            var (label, cipher) = body.Field switch
            {
                "account" => ("Bank account", p?.AccountCipher), "pan" => ("PAN", p?.PanCipher), "uan" => ("UAN", p?.UanCipher), "esi" => ("ESI number", p?.EsiCipher),
                _ => throw Rule.Invalid("Choose account, pan, uan or esi.", "field"),
            };
            if (string.IsNullOrEmpty(cipher)) throw Rule.NotFound($"{label} hasn’t been added yet.");
            // Recorded before the number is sent, so it can never be seen without a trace.
            await audit.AddAudit(me.Audit("paydetails.revealed", "PayDetails", e.EmployeeCode, $"{label} shown for {e.FullName}", $"Reason given: {body.Reason!.Trim()}"));
            return new { value = secrets.Unprotect(cipher) };
        }).Needs(Permissions.PayDetailsManage);

        group.MapGet("/import/template", () => Reply.CsvFile(EmployeeImportService.Template, "people-template.csv")).Needs(Permissions.EmployeeWrite);
        group.MapPost("/import", async (HttpRequest request, Actor me, EmployeeImportService importer, IAuditStore audit, bool dryRun = true) =>
        {
            using var reader = new StreamReader(request.Body);
            var csv = await reader.ReadToEndAsync();
            if (string.IsNullOrWhiteSpace(csv)) throw Rule.Invalid("This file is empty. Download the template and try again.");
            var result = await importer.Import(me.TenantId, csv, dryRun);
            if (result.CreatedRows > 0) await audit.AddAudit(me.Audit("employee.imported", "Employee", "bulk", $"{result.CreatedRows} people imported"));
            return result;
        }).Needs(Permissions.EmployeeWrite).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(5_000_000));
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static async Task Check(EmployeeBody body, Guid tenantId, Employee? existing, IPeopleStore people)
    {
        new Checks().Required(body.EmployeeCode, "employeeCode", "Enter an employee code.", 30).Required(body.FullName, "fullName", "Enter their full name.", 120).Email(body.Email)
            .Optional(body.Department, "department", 80).Optional(body.Designation, "designation", 80).Optional(body.Location, "location", 80).Optional(body.Grade, "grade", 30)
            .That(string.IsNullOrWhiteSpace(body.Phone) || System.Text.RegularExpressions.Regex.IsMatch(body.Phone, @"^\+?[0-9 ()-]{7,20}$"), "phone", "Enter a phone number with 7 to 15 digits.")
            .That(body.JoiningDate is null || body.JoiningDate > new DateOnly(1950, 1, 1), "joiningDate", "Check the joining date.").ThrowIfFailed();
        // Follow the chain upwards, so nobody ends up reporting to themselves through others.
        var next = Blank(body.ManagerEmployeeCode);
        for (var steps = 0; next is not null && steps < 50; steps++)
        {
            if (next.Equals(body.EmployeeCode, StringComparison.OrdinalIgnoreCase)) throw Rule.Invalid("This would make someone report to themselves.", "managerEmployeeCode");
            var manager = await people.FindEmployeeByCode(tenantId, next);
            if (manager is null && steps == 0) throw Rule.Invalid("We couldn’t find that manager.", "managerEmployeeCode");
            if (existing is null || manager is null) break;
            next = manager.ManagerEmployeeCode;
        }
    }

    private static async Task EnsurePlaces(Employee e, IPeopleStore people)
    {
        if (e.Department != "") await people.EnsureDepartment(e.TenantId, e.Department);
        if (e.Location != "") await people.EnsureLocation(e.TenantId, e.Location);
    }

    /// <summary>Whether payroll has what it needs for a person: a salary, a bank account and, for leavers, a last day.</summary>
    private static async Task<Func<Employee, string>> Readiness(Guid tenantId, IPeopleStore people, IPayrollStore payroll)
    {
        var salaries = (await payroll.ListSalaries(tenantId)).Select(s => s.EmployeeCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var banks = (await people.ListPayDetails(tenantId)).Where(p => p.HasBankAccount).Select(p => p.EmployeeCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return e => e.Status == EmployeeStatus.Exited ? e.ExitDate is null ? "NoLastDay" : "Left"
            : !salaries.Contains(e.EmployeeCode) ? "NoSalary" : !banks.Contains(e.EmployeeCode) ? "NoBankAccount" : "Ready";
    }

    private static void MapStructure(RouteGroupBuilder api)
    {
        api.MapGet("/departments", async (Actor me, IPeopleStore people) =>
        {
            var counts = (await people.ListEmployees(me.TenantId)).Where(e => e.Status != EmployeeStatus.Exited).GroupBy(e => e.Department, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
            return (await people.ListDepartments(me.TenantId)).Select(d => new { id = d.Id, name = d.Name, code = d.Code, headcount = counts.GetValueOrDefault(d.Name) });
        }).Needs(Permissions.EmployeeRead);
        api.MapPost("/departments", async (NameRequest body, Actor me, IPeopleStore people, IAuditStore audit) =>
        {
            new Checks().Required(body.Name, "name", "Enter a name.", 80).ThrowIfFailed();
            var d = await people.EnsureDepartment(me.TenantId, body.Name!);
            await audit.AddAudit(me.Audit("department.saved", "Department", d.Id.ToString(), $"{d.Name} department added"));
            return new { id = d.Id, name = d.Name, code = d.Code };
        }).Needs(Permissions.EmployeeWrite);
        api.MapGet("/locations", async (Actor me, IPeopleStore people) => (await people.ListLocations(me.TenantId)).Select(l => new { id = l.Id, name = l.Name, city = l.City, state = l.State })).Needs(Permissions.EmployeeRead);
        api.MapPost("/locations", async (LocationRequest body, Actor me, IPeopleStore people, IAuditStore audit) =>
        {
            new Checks().Required(body.Name, "name", "Enter a name.", 80).Optional(body.City, "city", 80).Optional(body.State, "state", 80).ThrowIfFailed();
            var l = await people.EnsureLocation(me.TenantId, body.Name!, body.City ?? "", body.State ?? "");
            await audit.AddAudit(me.Audit("location.saved", "WorkLocation", l.Id.ToString(), $"{l.Name} location added"));
            return new { id = l.Id, name = l.Name, city = l.City, state = l.State };
        }).Needs(Permissions.EmployeeWrite);

        api.MapGet("/hr/summary", async (Actor me, IPeopleStore people) =>
        {
            var all = await people.ListEmployees(me.TenantId);
            static Dictionary<string, int> Count(IEnumerable<string> values) => values.Where(v => v != "").GroupBy(v => v).ToDictionary(g => g.Key, g => g.Count());
            return new
            {
                total = all.Count, active = all.Count(e => e.Status != EmployeeStatus.Exited), byStatus = Count(all.Select(e => e.Status)), byDepartment = Count(all.Select(e => e.Department)), byLocation = Count(all.Select(e => e.Location)),
                nextCode = NextCode(all),
            };
        }).Needs(Permissions.EmployeeRead);

        api.MapGet("/org-chart", async (Actor me, IPeopleStore people) =>
        {
            var all = (await people.ListEmployees(me.TenantId)).Where(e => e.Status != EmployeeStatus.Exited).ToList();
            var codes = all.Select(e => e.EmployeeCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var reports = all.Where(e => e.ManagerEmployeeCode is not null).ToLookup(e => e.ManagerEmployeeCode!, StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            object Node(Employee e) => new
            {
                id = e.Id, employeeCode = e.EmployeeCode, fullName = e.FullName, designation = e.Designation, department = e.Department,
                reports = reports[e.EmployeeCode].Where(r => seen.Add(r.EmployeeCode)).Select(Node).ToList(),
            };
            var roots = all.Where(e => e.ManagerEmployeeCode is null || !codes.Contains(e.ManagerEmployeeCode)).Where(e => seen.Add(e.EmployeeCode)).Select(Node).ToList();
            // Anyone left reports in a circle, from data saved before that was refused. Show them rather than lose them.
            roots.AddRange(all.Where(e => seen.Add(e.EmployeeCode)).Select(Node).ToList());
            return roots;
        }).Needs(Permissions.EmployeeRead);
    }

    /// <summary>Suggests the code after the highest one in use, keeping its prefix and width (TN-087 gives TN-088).</summary>
    private static string NextCode(IReadOnlyList<Employee> all)
    {
        var last = all.Select(e => System.Text.RegularExpressions.Regex.Match(e.EmployeeCode, @"^(.*?)(\d+)$")).Where(m => m.Success && m.Groups[2].Length < 10)
            .OrderBy(m => int.Parse(m.Groups[2].Value)).LastOrDefault();
        return last is null ? "E-001" : last.Groups[1].Value + (int.Parse(last.Groups[2].Value) + 1).ToString().PadLeft(last.Groups[2].Length, '0');
    }

    private static void MapOnboarding(RouteGroupBuilder group)
    {
        group.MapGet("", async (Actor me, IPeopleStore people) => await people.ListOnboarding(me.TenantId)).Needs(Permissions.EmployeeRead);
        group.MapPost("", async (OnboardingRequest body, Actor me, IPeopleStore people, IAuditStore audit) =>
        {
            new Checks().Required(body.CandidateName, "candidateName", "Enter their name.", 120).Email(body.Email).Optional(body.Department, "department", 80).Optional(body.Designation, "designation", 80).ThrowIfFailed();
            var item = new OnboardingCase(Guid.NewGuid(), me.TenantId, body.CandidateName!.Trim(), body.Email!.Trim().ToLowerInvariant(), body.Department?.Trim() ?? "", body.Designation?.Trim() ?? "",
                body.JoiningDate ?? IndiaTime.Today(), "Invited", Onboarding.DefaultChecklist, []);
            await people.SaveOnboarding(item);
            await audit.AddAudit(me.Audit("onboarding.started", "OnboardingCase", item.Id.ToString(), $"Onboarding started for {item.CandidateName}", $"Joins {item.JoiningDate:d MMMM yyyy}"));
            return Results.Created($"/api/v1/onboarding/{item.Id}", item);
        }).Needs(Permissions.EmployeeWrite);
        group.MapPost("/{id:guid}/checklist", async (Guid id, ChecklistRequest body, Actor me, IPeopleStore people) =>
        {
            var item = await people.FindOnboarding(me.TenantId, id) ?? throw Rule.NotFound();
            if (item.Status == "Joined") throw Rule.Conflict($"{item.CandidateName} has already joined.");
            if (body.Item is null || !item.Checklist.Contains(body.Item)) throw Rule.Invalid("This isn’t on the checklist.", "item");
            var done = body.Done ? item.Completed.Append(body.Item).Distinct().ToList() : item.Completed.Where(c => c != body.Item).ToList();
            var updated = item with { Completed = done, Status = done.Count == item.Checklist.Count ? "Ready" : done.Count > 0 ? "DocsPending" : "Invited" };
            await people.SaveOnboarding(updated);
            return updated;
        }).Needs(Permissions.EmployeeWrite);
        group.MapPost("/{id:guid}/join", async (Guid id, JoinRequest body, Actor me, IPeopleStore people, IAuditStore audit) =>
        {
            var item = await people.FindOnboarding(me.TenantId, id) ?? throw Rule.NotFound();
            if (item.Status == "Joined") throw Rule.Conflict($"{item.CandidateName} has already joined.");
            new Checks().Required(body.EmployeeCode, "employeeCode", "Enter an employee code.", 30).ThrowIfFailed();
            if (await people.EmployeeCodeExists(me.TenantId, body.EmployeeCode!.Trim())) throw Rule.Conflict("This employee code is already used.");
            if (await people.EmployeeEmailExists(me.TenantId, item.Email)) throw Rule.Conflict("Someone already uses this email address.");
            var e = new Employee(Guid.NewGuid(), me.TenantId, body.EmployeeCode.Trim(), item.CandidateName, item.Email, item.Department, item.Designation, item.JoiningDate, Status: EmployeeStatus.Probation);
            await people.AddEmployee(e);
            await EnsurePlaces(e, people);
            await people.SaveOnboarding(item with { Status = "Joined" });
            await audit.AddAudit(me.Audit("onboarding.joined", "Employee", e.Id.ToString(), $"{e.FullName} joined", e.EmployeeCode));
            return Results.Created($"/api/v1/employees/{e.Id}", View(e));
        }).Needs(Permissions.EmployeeWrite);
    }

    // ---- Documents. The app keeps the number and a file name; it does not store files. ----
    public static async Task<EmployeeDocument> AddDocument(Guid tenantId, string code, DocumentBody body, IPeopleStore people, ISecretBox secrets)
    {
        var person = await people.FindEmployeeByCode(tenantId, code) ?? throw Rule.NotFound("We couldn’t find that person.");
        var number = Masking.Compact(body.Number ?? "");
        var checks = new Checks().OneOf(body.DocType, DocumentRules.Types, "docType", "Document").Optional(body.FileName, "fileName", 200)
            .That(number.Length is 0 or (>= 4 and <= 30), "number", "Check the number. It should have 4 to 30 characters.");
        if (body.DocType == "PAN") checks.That(Checks.IsPan(number), "number", "A PAN looks like ABCDE1234F.");
        if (body.DocType == "Aadhaar") checks.That(number.Length == 12 && number.All(char.IsAsciiDigit), "number", "An Aadhaar number has 12 digits.");
        checks.ThrowIfFailed();
        // Aadhaar is only ever kept masked. Other numbers are encrypted, because returns need them in full.
        var document = new EmployeeDocument(Guid.NewGuid(), tenantId, person.EmployeeCode, body.DocType!, number == "" ? "" : Masking.Mask(number), body.FileName?.Trim() ?? "", DocumentRules.Pending)
            { NumberCipher = number == "" || DocumentRules.KeepOnlyMasked(body.DocType!) ? "" : secrets.Protect(number), ExpiresOn = body.ExpiresOn };
        await people.SaveDocument(document);
        return document;
    }

    private static void MapDocuments(RouteGroupBuilder group)
    {
        group.MapGet("", async (string? employeeCode, Actor me, IPeopleStore people) =>
        {
            var everyone = (await people.ListEmployees(me.TenantId)).ToDictionary(e => e.EmployeeCode, StringComparer.OrdinalIgnoreCase);
            return (await people.ListDocuments(me.TenantId, employeeCode)).Select(d => new
            { d.Id, d.EmployeeCode, employeeName = everyone.GetValueOrDefault(d.EmployeeCode)?.FullName ?? d.EmployeeCode, d.DocType, d.MaskedNumber, d.FileName, d.Status, d.ExpiresOn, canReveal = d.NumberCipher != "" });
        }).Needs(Permissions.EmployeeWrite, Permissions.PayDetailsManage);
        // People payroll or HR still need a document from.
        group.MapGet("/missing", async (Actor me, IPeopleStore people) =>
        {
            var held = (await people.ListDocuments(me.TenantId)).Where(d => d.Status != "Rejected").ToLookup(d => d.EmployeeCode, d => d.DocType, StringComparer.OrdinalIgnoreCase);
            var pay = (await people.ListPayDetails(me.TenantId)).ToDictionary(p => p.EmployeeCode, StringComparer.OrdinalIgnoreCase);
            return (await people.ListEmployees(me.TenantId)).Where(e => e.Status != EmployeeStatus.Exited).SelectMany(e => new[]
            {
                held[e.EmployeeCode].Contains("PAN") || pay.GetValueOrDefault(e.EmployeeCode)?.PanCipher is { Length: > 0 } ? null : "PAN",
                pay.GetValueOrDefault(e.EmployeeCode)?.HasBankAccount == true ? null : "Bank proof",
            }.Where(t => t is not null).Select(t => new { e.EmployeeCode, employeeName = e.FullName, docType = t }));
        }).Needs(Permissions.EmployeeWrite, Permissions.PayDetailsManage);
        group.MapPost("/remind", async (RemindRequest body, Actor me, IPeopleStore people, Notifier notifier) =>
        {
            var e = await people.FindEmployeeByCode(me.TenantId, body.EmployeeCode ?? "") ?? throw Rule.NotFound("We couldn’t find that person.");
            new Checks().OneOf(body.About, DocumentRules.Types, "about", "Document").ThrowIfFailed();
            await notifier.Tell(me.TenantId, e.Email, $"Please add your {body.About}", $"{me.FullName} needs it for your record. Open My profile to add it.");
            return new { reminded = true };
        }).Needs(Permissions.EmployeeWrite, Permissions.PayDetailsManage);
        group.MapPost("", async (DocumentBody body, Actor me, IPeopleStore people, ISecretBox secrets, IAuditStore audit) =>
        {
            var d = await AddDocument(me.TenantId, body.EmployeeCode ?? "", body, people, secrets);
            await audit.AddAudit(me.Audit("document.added", "EmployeeDocument", d.Id.ToString(), $"{d.DocType} added for {d.EmployeeCode}"));
            return Results.Created($"/api/v1/documents/{d.Id}", View(d));
        }).Needs(Permissions.EmployeeWrite);
        group.MapPost("/{id:guid}/decision", async (Guid id, DocumentDecision body, Actor me, IPeopleStore people, IAuditStore audit) =>
        {
            new Checks().OneOf(body.Decision, DocumentRules.Decisions, "decision", "Decision").ThrowIfFailed();
            var d = await people.FindDocument(me.TenantId, id) ?? throw Rule.NotFound();
            if (me.Is(d.EmployeeCode)) throw Rule.Forbidden("Someone else has to check your own document.");
            var updated = d with { Status = body.Decision! };
            await people.SaveDocument(updated);
            // A checked PAN is the one payroll uses, unless somebody already entered one.
            if (d is { DocType: "PAN", NumberCipher.Length: > 0 } && updated.Status == "Verified")
            {
                var pay = await people.FindPayDetails(me.TenantId, d.EmployeeCode) ?? new PayDetails(Guid.NewGuid(), me.TenantId, d.EmployeeCode);
                if (pay.PanCipher == "") await people.SavePayDetails(pay with { PanCipher = d.NumberCipher, PanLast4 = Masking.Last4(d.MaskedNumber), UpdatedAt = DateTimeOffset.UtcNow });
            }
            await audit.AddAudit(me.Audit($"document.{body.Decision!.ToLowerInvariant()}", "EmployeeDocument", id.ToString(), $"{d.DocType} {body.Decision.ToLowerInvariant()} for {d.EmployeeCode}"));
            return View(updated);
        }).Needs(Permissions.EmployeeWrite);
        group.MapPost("/{id:guid}/reveal", async (Guid id, RevealRequest body, Actor me, IPeopleStore people, ISecretBox secrets, IAuditStore audit) =>
        {
            var d = await people.FindDocument(me.TenantId, id) ?? throw Rule.NotFound();
            new Checks().Required(body.Reason, "reason", "Say why you need to see it.").ThrowIfFailed();
            if (d.NumberCipher == "") throw Rule.NotFound("Only the last digits of this number are kept.");
            await audit.AddAudit(me.Audit("paydetails.revealed", "EmployeeDocument", id.ToString(), $"{d.DocType} shown for {d.EmployeeCode}", $"Reason given: {body.Reason!.Trim()}"));
            return new { value = secrets.Unprotect(d.NumberCipher) };
        }).Needs(Permissions.PayDetailsManage);
    }
}
