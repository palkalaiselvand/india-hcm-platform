const API = process.env.NEXT_PUBLIC_API_URL ?? "http://localhost:5000";
export async function login(tenantSlug: string, email: string, password: string) {
  const res = await fetch(`${API}/api/v1/auth/login`, {
    method: "POST", headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ tenantSlug, email, password }),
  });
  if (!res.ok) throw new Error("Invalid workspace, email or password.");
  return res.json() as Promise<{ token: string; tenant: { name: string; slug: string } }>;
}
