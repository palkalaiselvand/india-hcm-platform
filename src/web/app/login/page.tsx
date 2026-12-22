"use client";
import { useState } from "react";
import { login } from "../../lib/api";

export default function LoginPage() {
  const [tenantSlug, setTenantSlug] = useState("technova-solutions");
  const [email, setEmail] = useState("admin@technova.example");
  const [password, setPassword] = useState("");
  const [message, setMessage] = useState("");

  async function onSubmit(e: React.FormEvent) {
    e.preventDefault(); setMessage("");
    try {
      const result = await login(tenantSlug, email, password);
      localStorage.setItem("hcm_token", result.token);
      setMessage(`Signed in to ${result.tenant.name}. Tenant isolation is enforced by your token.`);
    } catch (err) { setMessage(err instanceof Error ? err.message : "Sign in failed."); }
  }
  return (
    <section className="card" style={{ maxWidth: 440, margin: "0 auto" }}>
      <h1>Sign in</h1>
      <p className="muted">Demo: workspace <code>technova-solutions</code>, password <code>Demo@12345</code></p>
      <form onSubmit={onSubmit}>
        <div className="field"><label htmlFor="ws">Workspace</label>
          <input id="ws" value={tenantSlug} onChange={e => setTenantSlug(e.target.value)} required /></div>
        <div className="field"><label htmlFor="email">Email</label>
          <input id="email" type="email" value={email} onChange={e => setEmail(e.target.value)} required /></div>
        <div className="field"><label htmlFor="pw">Password</label>
          <input id="pw" type="password" value={password} onChange={e => setPassword(e.target.value)} required /></div>
        <button className="btn" type="submit">Sign in</button>
      </form>
      {message && <p role="status">{message}</p>}
    </section>
  );
}
