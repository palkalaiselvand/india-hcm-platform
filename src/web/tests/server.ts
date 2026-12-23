import { vi } from "vitest";

type Reply = { status?: number; body?: unknown };
export type Call = { method: string; path: string; body: unknown; token: string | null };

/** Stands in for the API. `answer` gets each call and returns what the API would. */
export function fakeApi(answer: (call: Call) => Reply | undefined) {
  const calls: Call[] = [];
  vi.stubGlobal("fetch", vi.fn(async (url: string, init: RequestInit = {}) => {
    const headers = init.headers as Record<string, string> | undefined;
    const call: Call = { method: init.method ?? "GET", path: url.replace(/^.*\/api\/v1/, ""), body: typeof init.body === "string" && headers?.["Content-Type"] === "application/json" ? JSON.parse(init.body) : init.body, token: headers?.Authorization?.replace("Bearer ", "") ?? null };
    calls.push(call);
    const { status = 200, body = {} } = answer(call) ?? { status: 404, body: { error: `No answer for ${call.method} ${call.path}` } };
    return new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
  }));
  return calls;
}
export const signedIn = (over = {}) => ({
  userId: "u1", tenant: "TechNova Solutions", tenantSlug: "technova-solutions", plan: "Growth", fullName: "Priya Menon", email: "priya@technova.example", roles: ["PayrollAdmin"], roleLabel: "Payroll admin",
  permissions: ["employee.read", "payroll.read", "payroll.prepare"], employeeCode: "TN-010", mfaEnabled: false, mfaSetupRequired: false, brandColour: "Peacock", weekend: "SaturdayAndSunday", unread: 0, ...over,
});
