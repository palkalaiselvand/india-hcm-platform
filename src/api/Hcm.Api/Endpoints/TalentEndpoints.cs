using Hcm.Application;
using Hcm.Domain;

namespace Hcm.Api.Endpoints;

public sealed record GoalRequest(string? EmployeeCode, string? Title, string? Description, int Weightage, DateOnly DueDate);
public sealed record ReviewRequest(string? EmployeeCode, string? Cycle, int SelfRating, int ManagerRating, string? Comments);
public sealed record JobRequest(string? Title, string? Department, string? Location, int? Openings);
public sealed record JobStatusRequest(string? Status);
public sealed record CandidateRequest(string? Name, string? Email, decimal? ExpectedCtc);
public sealed record StageRequest(string? Stage, DateOnly? JoiningDate);
public sealed record AssetRequest(string? AssetTag, string? Name, string? Category);
public sealed record AssignRequest(string? EmployeeCode);

/// <summary>Goals, reviews, hiring and assets.</summary>
public static class TalentEndpoints
{
    public static async Task<Goal> SetProgress(ITalentStore talent, Goal goal, int progress)
    {
        new Checks().That(progress is >= 0 and <= 100, "progress", "Choose between 0 and 100%.").ThrowIfFailed();
        var updated = goal with { Progress = progress, Status = progress == 100 ? "Completed" : "Active" };
        await talent.SaveGoal(updated);
        return updated;
    }

    public static void MapTalent(this RouteGroupBuilder api)
    {
        MapPerformance(api);
        MapHiring(api);
        MapAssets(api);
    }

    private static async Task<Employee> VisiblePerson(Actor me, IPeopleStore people, string? code) =>
        await people.FindEmployeeByCode(me.TenantId, code ?? "") is { } e && Team.CanSee(me, e) ? e : throw Rule.NotFound("We couldn’t find that person.");

    private static void MapPerformance(RouteGroupBuilder api)
    {
        var goals = api.MapGroup("/goals");
        goals.MapGet("", async (string? employeeCode, Actor me, ITalentStore talent, IPeopleStore people) =>
        {
            var visible = await TimeEndpoints.Visible(me, people);
            return (await talent.ListGoals(me.TenantId, employeeCode)).Where(g => visible.ContainsKey(g.EmployeeCode)).Select(g => new
            {
                g.Id, g.EmployeeCode, employeeName = visible[g.EmployeeCode].FullName, visible[g.EmployeeCode].Department, g.Title, g.Description, g.Weightage, g.Progress, g.Status, g.DueDate,
                canChange = Team.CanDecide(me, visible[g.EmployeeCode]) || me.Is(g.EmployeeCode),
            });
        }).Needs(Permissions.EmployeeRead);
        // Managers set goals for their own reports; HR for anyone.
        goals.MapPost("", async (GoalRequest body, Actor me, ITalentStore talent, IPeopleStore people, IAuditStore audit) =>
        {
            var person = await VisiblePerson(me, people, body.EmployeeCode);
            if (!Team.CanDecide(me, person)) throw Rule.Forbidden($"Only {person.FullName}’s manager or HR can set their goals.");
            new Checks().Required(body.Title, "title", "Enter the goal.", 200).Optional(body.Description, "description", 1000).That(body.Weightage is >= 1 and <= 100, "weightage", "Choose between 1 and 100%.")
                .That(body.DueDate.Year is >= 2000 and <= 2100, "dueDate", "Choose a date.").ThrowIfFailed();
            var total = (await talent.ListGoals(me.TenantId, person.EmployeeCode)).Where(g => g.Status == "Active").Sum(g => g.Weightage) + body.Weightage;
            if (total > 100) throw Rule.Invalid($"This would bring {person.FullName}’s goals to {total}%. Keep the total at 100% or less.", "weightage");
            var goal = new Goal(Guid.NewGuid(), me.TenantId, person.EmployeeCode, body.Title!.Trim(), body.Description?.Trim() ?? "", body.Weightage, 0, "Active", body.DueDate);
            await talent.SaveGoal(goal);
            await audit.AddAudit(me.Audit("goal.created", "Goal", goal.Id.ToString(), $"Goal set for {person.FullName}", goal.Title));
            return Results.Created($"/api/v1/goals/{goal.Id}", goal);
        }).Needs(Permissions.LeaveApprove);
        goals.MapPost("/{id:guid}/progress", async (Guid id, ProgressRequest body, Actor me, ITalentStore talent, IPeopleStore people) =>
        {
            var goal = await talent.FindGoal(me.TenantId, id) ?? throw Rule.NotFound();
            var person = await VisiblePerson(me, people, goal.EmployeeCode);
            return Team.CanDecide(me, person) || me.Is(goal.EmployeeCode) ? await SetProgress(talent, goal, body.Progress) : throw Rule.Forbidden($"Only {person.FullName}, their manager or HR can change this.");
        }).Needs(Permissions.LeaveApprove);

        var reviews = api.MapGroup("/reviews");
        reviews.MapGet("", async (string? employeeCode, Actor me, ITalentStore talent, IPeopleStore people) =>
        {
            var visible = await TimeEndpoints.Visible(me, people);
            return (await talent.ListReviews(me.TenantId, employeeCode)).Where(r => visible.ContainsKey(r.EmployeeCode))
                .Select(r => new { r.Id, r.EmployeeCode, employeeName = visible[r.EmployeeCode].FullName, visible[r.EmployeeCode].Department, r.Cycle, r.SelfRating, r.ManagerRating, r.Comments, r.Status });
        }).Needs(Permissions.EmployeeRead);
        reviews.MapPost("", async (ReviewRequest body, Actor me, ITalentStore talent, IPeopleStore people, IAuditStore audit) =>
        {
            var person = await VisiblePerson(me, people, body.EmployeeCode);
            if (!Team.CanDecide(me, person)) throw Rule.Forbidden($"Only {person.FullName}’s manager or HR can review them.");
            new Checks().Required(body.Cycle, "cycle", "Enter the review period.", 40).That(body.SelfRating is >= 0 and <= 5, "selfRating", "Choose between 0 and 5.").That(body.ManagerRating is >= 0 and <= 5, "managerRating", "Choose between 0 and 5.")
                .Optional(body.Comments, "comments", 2000).ThrowIfFailed();
            var review = new PerformanceReview(Guid.NewGuid(), me.TenantId, person.EmployeeCode, body.Cycle!.Trim(), body.SelfRating, body.ManagerRating, body.Comments?.Trim() ?? "", "Submitted");
            await talent.SaveReview(review);
            await audit.AddAudit(me.Audit("review.submitted", "PerformanceReview", review.Id.ToString(), $"Review saved for {person.FullName}", review.Cycle));
            return Results.Created($"/api/v1/reviews/{review.Id}", review);
        }).Needs(Permissions.LeaveApprove);
    }

    private static void MapHiring(RouteGroupBuilder api)
    {
        api.MapGet("/jobs", async (Actor me, ITalentStore talent) =>
        {
            var candidates = (await talent.ListCandidates(me.TenantId)).ToLookup(c => c.JobId);
            return (await talent.ListJobs(me.TenantId)).Select(j => new { job = j, pipeline = candidates[j.Id].GroupBy(c => c.Stage).ToDictionary(g => g.Key, g => g.Count()) });
        }).Needs(Permissions.EmployeeRead);
        api.MapPost("/jobs", async (JobRequest body, Actor me, ITalentStore talent, IAuditStore audit) =>
        {
            new Checks().Required(body.Title, "title", "Enter the job title.", 120).Required(body.Department, "department", "Choose a department.", 80).Optional(body.Location, "location", 80)
                .That(body.Openings is null or >= 1 and <= 1000, "openings", "Choose at least 1 opening.").ThrowIfFailed();
            var job = new JobOpening(Guid.NewGuid(), me.TenantId, body.Title!.Trim(), body.Department!.Trim(), body.Location?.Trim() ?? "", body.Openings ?? 1, "Open");
            await talent.SaveJob(job);
            await audit.AddAudit(me.Audit("job.opened", "JobOpening", job.Id.ToString(), $"{job.Title} opened", job.Department));
            return Results.Created($"/api/v1/jobs/{job.Id}", job);
        }).Needs(Permissions.EmployeeWrite);
        api.MapPost("/jobs/{jobId:guid}/status", async (Guid jobId, JobStatusRequest body, Actor me, ITalentStore talent) =>
        {
            new Checks().OneOf(body.Status, ["Open", "Closed"], "status", "Status").ThrowIfFailed();
            var job = await talent.FindJob(me.TenantId, jobId) ?? throw Rule.NotFound();
            await talent.SaveJob(job with { Status = body.Status! });
            return job with { Status = body.Status! };
        }).Needs(Permissions.EmployeeWrite);
        api.MapGet("/jobs/{jobId:guid}/candidates", async (Guid jobId, Actor me, ITalentStore talent) =>
            await talent.FindJob(me.TenantId, jobId) is null ? throw Rule.NotFound() : await talent.ListCandidates(me.TenantId, jobId)).Needs(Permissions.EmployeeWrite);
        api.MapPost("/jobs/{jobId:guid}/candidates", async (Guid jobId, CandidateRequest body, Actor me, ITalentStore talent) =>
        {
            var job = await talent.FindJob(me.TenantId, jobId) ?? throw Rule.NotFound();
            if (job.Status != "Open") throw Rule.Conflict("This job is closed.");
            new Checks().Required(body.Name, "name", "Enter their name.", 120).Email(body.Email).Money(body.ExpectedCtc ?? 0, "expectedCtc", 1_000_000_000m).ThrowIfFailed();
            var candidate = new Candidate(Guid.NewGuid(), me.TenantId, jobId, body.Name!.Trim(), body.Email!.Trim().ToLowerInvariant(), "Applied", body.ExpectedCtc ?? 0);
            await talent.SaveCandidate(candidate);
            return Results.Created($"/api/v1/candidates/{candidate.Id}", candidate);
        }).Needs(Permissions.EmployeeWrite);
        api.MapPost("/candidates/{id:guid}/stage", async (Guid id, StageRequest body, Actor me, ITalentStore talent, IPeopleStore people, IAuditStore audit) =>
        {
            new Checks().OneOf(body.Stage, CandidateStages.All, "stage", "Stage").ThrowIfFailed();
            var candidate = await talent.FindCandidate(me.TenantId, id) ?? throw Rule.NotFound();
            if (candidate.Stage == "Hired") throw Rule.Conflict($"{candidate.Name} is already hired.");
            var updated = candidate with { Stage = body.Stage! };
            await talent.SaveCandidate(updated);
            OnboardingCase? onboarding = null;
            if (body.Stage == "Hired")
            {
                var job = await talent.FindJob(me.TenantId, candidate.JobId);
                onboarding = new OnboardingCase(Guid.NewGuid(), me.TenantId, candidate.Name, candidate.Email, job?.Department ?? "", job?.Title ?? "", body.JoiningDate ?? IndiaTime.Today().AddDays(14), "Invited", Onboarding.DefaultChecklist, []);
                await people.SaveOnboarding(onboarding);
                await audit.AddAudit(me.Audit("candidate.hired", "Candidate", id.ToString(), $"{candidate.Name} hired", job?.Title ?? ""));
            }
            return new { candidate = updated, onboarding };
        }).Needs(Permissions.EmployeeWrite);
    }

    private static void MapAssets(RouteGroupBuilder api)
    {
        var assets = api.MapGroup("/assets");
        assets.MapGet("", async (Actor me, ITalentStore talent, IPeopleStore people) =>
        {
            var holders = (await people.ListEmployees(me.TenantId)).ToDictionary(e => e.EmployeeCode, StringComparer.OrdinalIgnoreCase);
            return (await talent.ListAssets(me.TenantId)).Select(a =>
            {
                var holder = a.AssignedTo is null ? null : holders.GetValueOrDefault(a.AssignedTo);
                return new { a.Id, a.AssetTag, a.Name, a.Category, a.AssignedTo, assignedName = holder?.FullName ?? a.AssignedTo, a.Status, holderLeft = holder?.Status == EmployeeStatus.Exited, holderLeftOn = holder?.ExitDate, holderEmail = holder?.Email };
            });
        }).Needs(Permissions.EmployeeRead);
        assets.MapPost("", async (AssetRequest body, Actor me, ITalentStore talent, IAuditStore audit) =>
        {
            new Checks().Required(body.AssetTag, "assetTag", "Enter the tag on the asset.", 40).Required(body.Name, "name", "Enter what it is.", 120).Optional(body.Category, "category", 40).ThrowIfFailed();
            if ((await talent.ListAssets(me.TenantId)).Any(a => a.AssetTag.Equals(body.AssetTag!.Trim(), StringComparison.OrdinalIgnoreCase))) throw Rule.Conflict("This asset tag is already used.");
            var asset = new Asset(Guid.NewGuid(), me.TenantId, body.AssetTag!.Trim(), body.Name!.Trim(), string.IsNullOrWhiteSpace(body.Category) ? "Laptop" : body.Category.Trim(), null, "Available");
            await talent.SaveAsset(asset);
            await audit.AddAudit(me.Audit("asset.added", "Asset", asset.Id.ToString(), $"{asset.Name} added", asset.AssetTag));
            return Results.Created($"/api/v1/assets/{asset.Id}", asset);
        }).Needs(Permissions.EmployeeWrite);
        assets.MapPost("/{id:guid}/assign", async (Guid id, AssignRequest body, Actor me, ITalentStore talent, IPeopleStore people, IAuditStore audit) =>
        {
            var asset = await talent.FindAsset(me.TenantId, id) ?? throw Rule.NotFound();
            var person = string.IsNullOrWhiteSpace(body.EmployeeCode) ? null : await people.FindEmployeeByCode(me.TenantId, body.EmployeeCode) ?? throw Rule.NotFound("We couldn’t find that person.");
            if (person is not null && asset.Status == "Assigned") throw Rule.Conflict($"This is with {asset.AssignedTo}. Take it back first.");
            if (person?.Status == EmployeeStatus.Exited) throw Rule.Conflict($"{person.FullName} has left the company.");
            var updated = asset with { AssignedTo = person?.EmployeeCode, Status = person is null ? "Available" : "Assigned" };
            await talent.SaveAsset(updated);
            await audit.AddAudit(me.Audit(person is null ? "asset.returned" : "asset.assigned", "Asset", id.ToString(), person is null ? $"{asset.Name} returned" : $"{asset.Name} given to {person.FullName}", asset.AssetTag));
            return updated;
        }).Needs(Permissions.EmployeeWrite);
    }
}
