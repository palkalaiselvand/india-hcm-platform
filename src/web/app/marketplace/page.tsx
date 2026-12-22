"use client";
import { useEffect, useState } from "react";
import { authHeaders } from "../../lib/api";
const API = process.env.NEXT_PUBLIC_API_URL ?? "http://localhost:5000";
type App = { id: string; name: string; category: string; description: string; installed: boolean };

export default function MarketplacePage() {
  const [apps, setApps] = useState<App[]>([]);
  const [message, setMessage] = useState("");
  async function load() {
    const res = await fetch(`${API}/api/v1/marketplace/apps`, { headers: authHeaders() });
    if (res.ok) setApps(await res.json()); else setMessage("Sign in first.");
  }
  useEffect(() => { load(); }, []);
  async function install(id: string) {
    const res = await fetch(`${API}/api/v1/marketplace/apps/${id}/install`,
      { method: "POST", headers: authHeaders() });
    setMessage(res.ok ? "Installed for your workspace." : "Install failed — admin role required.");
    load();
  }
  return (<>
    <h1>Marketplace</h1>
    <p className="muted">Integrations install per workspace. API keys and webhooks are tenant-scoped.</p>
    {message && <p role="status">{message}</p>}
    <div className="grid">{apps.map(a => (
      <section className="card" key={a.id}>
        <strong>{a.name}</strong> <span className="badge">{a.category}</span>
        <div className="muted">{a.description}</div>
        <div className="toolbar">
          {a.installed ? <span className="badge">Installed</span>
            : <button className="btn btn-auto" onClick={() => install(a.id)}>Install</button>}
        </div>
      </section>))}</div>
  </>);
}
