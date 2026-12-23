"use client";
import { useEffect, useState } from "react";
import { authHeaders } from "../../lib/api";
const API = process.env.NEXT_PUBLIC_API_URL ?? "http://localhost:5000";
const inr = (n: number) => "₹" + n.toLocaleString("en-IN");
type Slip = { month: string; gross: number; pf: number; esi: number; professionalTax: number; tds: number; net: number };
type Note = { subject: string; body: string; status: string };

export default function MePage() {
  const [slips, setSlips] = useState<Slip[]>([]);
  const [notes, setNotes] = useState<Note[]>([]);
  const [message, setMessage] = useState("");
  useEffect(() => { (async () => {
    const r1 = await fetch(`${API}/api/v1/me/payslips`, { headers: authHeaders() });
    if (r1.ok) setSlips(await r1.json()); else setMessage("Sign in first.");
    const r2 = await fetch(`${API}/api/v1/me/notifications`, { headers: authHeaders() });
    if (r2.ok) setNotes(await r2.json());
  })(); }, []);
  return (<>
    <h1>My payslips</h1>
    {message && <p role="status">{message}</p>}
    <div className="grid">{slips.map(s => (
      <section className="card" key={s.month}>
        <strong>{s.month}</strong>
        <div className="muted">Gross {inr(s.gross)} · PF {inr(s.pf)} · ESI {inr(s.esi)} ·
          PT {inr(s.professionalTax)} · TDS {inr(s.tds)}</div>
        <div><strong>Net {inr(s.net)}</strong></div>
      </section>))}</div>
    {slips.length === 0 && !message && <p className="muted">No payslips yet.</p>}
    <h2>Notifications</h2>
    <div className="grid">{notes.map((n, i) => (
      <section className="card" key={i}><strong>{n.subject}</strong>
        <div className="muted">{n.body}</div><span className="badge">{n.status}</span></section>))}</div>
  </>);
}
