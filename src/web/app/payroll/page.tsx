"use client";
import { useState } from "react";
import { authHeaders } from "../../lib/api";
const API = process.env.NEXT_PUBLIC_API_URL ?? "http://localhost:5000";
type Slip = { employeeCode: string; gross: number; pf: number; esi: number;
  professionalTax: number; tds: number; net: number; taxRuleVersion: number };
const inr = (n: number) => "₹" + n.toLocaleString("en-IN");

export default function PayrollPage() {
  const [month, setMonth] = useState("2026-12");
  const [slips, setSlips] = useState<Slip[]>([]);
  const [runId, setRunId] = useState("");
  const [message, setMessage] = useState("");
  async function run() {
    const res = await fetch(`${API}/api/v1/payroll/runs`, { method: "POST",
      headers: { "Content-Type": "application/json", ...authHeaders() },
      body: JSON.stringify({ month }) });
    if (!res.ok) { setMessage("Payroll failed — assign salaries first (API) and sign in as admin."); return; }
    const data = await res.json();
    setSlips(data.payslips); setRunId(data.run.id);
    setMessage(`Preview for ${month}: ${data.run.employeeCount} employees, net ${inr(data.run.totalNet)} (tax rules v${data.run.taxRuleVersion})`);
  }
  async function approve() {
    const res = await fetch(`${API}/api/v1/payroll/runs/${runId}/approve`, { method: "POST", headers: authHeaders() });
    setMessage(res.ok ? "Payroll approved and frozen." : "Approval failed.");
  }
  return (<>
    <h1>Payroll</h1>
    <p className="muted">India tax engine: PF, ESI, Professional Tax and TDS from versioned,
      customisable rule sets — a Budget change is a new version, not a release.</p>
    <div className="toolbar">
      <input aria-label="Payroll month" value={month} onChange={e => setMonth(e.target.value)} />
      <button className="btn btn-auto" onClick={run}>Run preview</button>
      {runId && <button className="btn btn-auto" onClick={approve}>Approve &amp; freeze</button>}
    </div>
    {message && <p role="status">{message}</p>}
    <div className="grid">{slips.map(s => (
      <section className="card" key={s.employeeCode}>
        <strong>{s.employeeCode}</strong> <span className="badge">Net {inr(s.net)}</span>
        <div className="muted">Gross {inr(s.gross)} · PF {inr(s.pf)} · ESI {inr(s.esi)}</div>
        <div className="muted">PT {inr(s.professionalTax)} · TDS {inr(s.tds)} · Rules v{s.taxRuleVersion}</div>
      </section>))}</div>
  </>);
}
