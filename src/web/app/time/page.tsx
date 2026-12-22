"use client";
import { useEffect, useState } from "react";
import { authHeaders } from "../../lib/api";
const API = process.env.NEXT_PUBLIC_API_URL ?? "http://localhost:5000";
type Leave = { id: string; employeeCode: string; leaveType: string; from: string; to: string; days: number; status: string };

export default function TimePage() {
  const [code, setCode] = useState("TN-001");
  const [leave, setLeave] = useState<Leave[]>([]);
  const [message, setMessage] = useState("");
  const [form, setForm] = useState({ leaveType: "Casual", from: "", to: "", reason: "" });
  async function load() {
    const res = await fetch(`${API}/api/v1/leave`, { headers: authHeaders() });
    if (res.ok) setLeave(await res.json());
  }
  useEffect(() => { load(); }, []);
  async function clock(action: string) {
    const res = await fetch(`${API}/api/v1/attendance/${action}`, { method: "POST",
      headers: { "Content-Type": "application/json", ...authHeaders() },
      body: JSON.stringify({ employeeCode: code, source: "Web" }) });
    setMessage(res.ok ? `${action} done for ${code}` : "Clock action failed — check employee code / sign-in.");
  }
  async function apply(e: React.FormEvent) {
    e.preventDefault();
    const res = await fetch(`${API}/api/v1/leave`, { method: "POST",
      headers: { "Content-Type": "application/json", ...authHeaders() },
      body: JSON.stringify({ employeeCode: code, ...form }) });
    setMessage(res.ok ? "Leave applied — pending approval." : "Leave failed — check dates / overlap.");
    load();
  }
  async function decide(id: string, decision: string) {
    await fetch(`${API}/api/v1/leave/${id}/decision`, { method: "POST",
      headers: { "Content-Type": "application/json", ...authHeaders() },
      body: JSON.stringify({ decision }) });
    load();
  }
  return (<>
    <h1>Time &amp; Leave</h1>
    <div className="field" style={{ maxWidth: 320 }}><label htmlFor="code">Employee code</label>
      <input id="code" value={code} onChange={e => setCode(e.target.value)} /></div>
    <div className="toolbar">
      <button className="btn btn-auto" onClick={() => clock("clock-in")}>Clock in</button>
      <button className="btn btn-auto" onClick={() => clock("clock-out")}>Clock out</button>
    </div>
    <section className="card"><h2>Apply leave</h2>
      <form onSubmit={apply}>
        <div className="field"><label htmlFor="type">Type</label>
          <input id="type" value={form.leaveType} onChange={e => setForm({ ...form, leaveType: e.target.value })} /></div>
        <div className="field"><label htmlFor="from">From</label>
          <input id="from" type="date" required value={form.from} onChange={e => setForm({ ...form, from: e.target.value })} /></div>
        <div className="field"><label htmlFor="to">To</label>
          <input id="to" type="date" required value={form.to} onChange={e => setForm({ ...form, to: e.target.value })} /></div>
        <div className="field"><label htmlFor="reason">Reason</label>
          <input id="reason" value={form.reason} onChange={e => setForm({ ...form, reason: e.target.value })} /></div>
        <button className="btn btn-auto" type="submit">Apply</button>
      </form></section>
    {message && <p role="status">{message}</p>}
    <h2>Leave requests</h2>
    <div className="grid">{leave.map(l => (
      <section className="card" key={l.id}>
        <strong>{l.employeeCode}</strong> <span className="badge">{l.status}</span>
        <div className="muted">{l.leaveType} · {l.from} → {l.to} · {l.days} day(s)</div>
        {l.status === "Pending" && <div className="toolbar">
          <button className="btn btn-auto" onClick={() => decide(l.id, "Approved")}>Approve</button>
          <button className="btn btn-auto" onClick={() => decide(l.id, "Rejected")}>Reject</button></div>}
      </section>))}</div>
  </>);
}
