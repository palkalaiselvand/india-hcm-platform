const API = process.env.NEXT_PUBLIC_API_URL ?? "http://localhost:5000";
export async function login(tenantSlug: string, email: string, password: string) {
  const res = await fetch(`${API}/api/v1/auth/login`, {
    method: "POST", headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ tenantSlug, email, password }),
  });
  if (!res.ok) throw new Error("Invalid workspace, email or password.");
  return res.json() as Promise<{ token: string; tenant: { name: string; slug: string } }>;
}

export function authHeaders(): Record<string, string> {
  const token = typeof window !== "undefined" ? localStorage.getItem("hcm_token") : null;
  return token ? { Authorization: `Bearer ${token}` } : {};
}
export async function listEmployees(search = "") {
  const res = await fetch(`${API}/api/v1/employees?search=${encodeURIComponent(search)}&pageSize=100`,
    { headers: authHeaders() });
  if (!res.ok) throw new Error("Sign in first, then load employees.");
  return res.json() as Promise<{ items: Employee[]; total: number }>;
}
export type Employee = { id: string; employeeCode: string; fullName: string; email: string;
  department: string; designation: string; location: string; status: string; managerEmployeeCode?: string };
export async function importEmployees(csv: string, dryRun: boolean) {
  const res = await fetch(`${API}/api/v1/employees/import?dryRun=${dryRun}`, {
    method: "POST", headers: { "Content-Type": "text/csv", ...authHeaders() }, body: csv });
  if (!res.ok) throw new Error("Import failed. Sign in as an admin and check the CSV.");
  return res.json() as Promise<{ dryRun: boolean; totalRows: number; validRows: number; createdRows: number;
    rows: { row: number; employeeCode: string; status: string; errors: string[] }[] }>;
}
