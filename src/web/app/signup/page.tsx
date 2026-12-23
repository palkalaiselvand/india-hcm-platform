"use client";
import { useState } from "react";
const API = process.env.NEXT_PUBLIC_API_URL ?? "http://localhost:5000";

export default function SignupPage() {
  const [step, setStep] = useState(1);
  const [company, setCompany] = useState("");
  const [name, setName] = useState("");
  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [plan, setPlan] = useState("growth");
  const [message, setMessage] = useState("");

  async function finish() {
    const res = await fetch(`${API}/api/v1/tenants/signup`, {
      method: "POST", headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ companyName: company, adminName: name, email, password }),
    });
    const data = await res.json().catch(() => ({}));
    if (!res.ok) { setMessage(data.error ?? "Signup failed."); return; }
    window.localStorage.setItem("hcm_token", data.token);
    await fetch(`${API}/api/v1/billing/subscribe`, {
      method: "POST",
      headers: { "Content-Type": "application/json", Authorization: `Bearer ${data.token}` },
      body: JSON.stringify({ planId: plan }),
    });
    await fetch(`${API}/api/v1/holidays/seed-india/${new Date().getFullYear() + 1}`, {
      method: "POST", headers: { Authorization: `Bearer ${data.token}` },
    });
    setMessage(`Workspace "${data.tenant.slug}" is ready on the ${plan} plan. ` +
      "Next: import employees from the Import page.");
    setStep(4);
  }

  return (<>
    <h1>Create your workspace</h1>
    <p className="muted">Step {Math.min(step, 3)} of 3 — company, admin, plan.</p>
    {message && <p role="status">{message}</p>}
    {step === 1 && (<div className="card">
      <label>Company name<input value={company} onChange={e => setCompany(e.target.value)}
        placeholder="Kovai Textiles" /></label>
      <button className="btn" disabled={company.trim().length < 2} onClick={() => setStep(2)}>Continue</button>
    </div>)}
    {step === 2 && (<div className="card">
      <label>Your name<input value={name} onChange={e => setName(e.target.value)} /></label>
      <label>Work email<input type="email" value={email} onChange={e => setEmail(e.target.value)} /></label>
      <label>Password (10+ characters)<input type="password" value={password}
        onChange={e => setPassword(e.target.value)} /></label>
      <button className="btn" disabled={!email.includes("@") || password.length < 10}
        onClick={() => setStep(3)}>Continue</button>
    </div>)}
    {step === 3 && (<div className="card">
      {["starter", "growth", "enterprise"].map(p => (
        <label key={p}><input type="radio" name="plan" checked={plan === p}
          onChange={() => setPlan(p)} /> {p[0].toUpperCase() + p.slice(1)}</label>))}
      <button className="btn" onClick={finish}>Create workspace</button>
    </div>)}
    {step === 4 && <p><a href="/employees/import">Import employees →</a></p>}
  </>);
}
