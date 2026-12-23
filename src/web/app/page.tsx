"use client";
import { useEffect, useState } from "react";
import { authHeaders } from "../lib/api";
const API = process.env.NEXT_PUBLIC_API_URL ?? "http://localhost:5000";
const FEATURES = [
  ["HR Core", "Employees, departments, org chart, CSV import"],
  ["Time & Leave", "Attendance, shifts, working-day leave, holidays"],
  ["Payroll + Tax", "Customisable India tax rules, PF/ESI/PT/TDS, payslips"],
  ["Compliance", "PF/ESI/PT/TDS registers, bank file, Form 16 data"],
  ["Marketplace", "Tally, Zoho, biometric sync, API keys & webhooks"],
  ["Security", "Tenant isolation, MFA, SSO, audit log, DPDP-ready"],
];
const PLANS = [
  ["Starter", "₹49", "HR Core, Leave, ESS"],
  ["Growth", "₹99", "Payroll, Tax, Compliance, Marketplace"],
  ["Enterprise", "₹199", "SSO, AI, ATS, Performance, priority support"],
];
type Overview = { headcount: number; openJobs: number; pendingLeave: number;
  latestPayroll: { month: string; totalNet: number } | null };

export default function Home() {
  const [overview, setOverview] = useState<Overview | null>(null);
  useEffect(() => { (async () => {
    const res = await fetch(`${API}/api/v1/analytics/overview`, { headers: authHeaders() });
    if (res.ok) setOverview(await res.json());
  })(); }, []);
  return (<>
    <h1>India HCM — HR, Payroll & Tax, built for India</h1>
    <p className="muted">Onboard your company in minutes. Every customer&apos;s data is
      isolated by tenant in one secure platform, with a fully customisable tax engine.</p>
    <div className="toolbar">
      <a className="btn btn-auto" href="/signup">Start free workspace</a>
      <a className="btn btn-auto" href="/login">Sign in</a>
    </div>
    {overview && (
      <div className="grid">
        <section className="card"><div className="muted">Employees</div>
          <div className="stat">{overview.headcount}</div></section>
        <section className="card"><div className="muted">Open jobs</div>
          <div className="stat">{overview.openJobs}</div></section>
        <section className="card"><div className="muted">Pending leave</div>
          <div className="stat">{overview.pendingLeave}</div></section>
        <section className="card"><div className="muted">Latest payroll net</div>
          <div className="stat">{overview.latestPayroll
            ? "₹" + overview.latestPayroll.totalNet.toLocaleString("en-IN") : "—"}</div>
          <div className="muted">{overview.latestPayroll?.month ?? ""}</div></section>
      </div>)}
    <h2>Everything in one platform</h2>
    <div className="grid">{FEATURES.map(([t, d]) => (
      <section className="card" key={t}><strong>{t}</strong>
        <div className="muted">{d}</div></section>))}</div>
    <h2>Pricing — per employee / month</h2>
    <div className="grid">{PLANS.map(([t, price, d]) => (
      <section className="card" key={t}><strong>{t}</strong>
        <div className="stat">{price}</div><div className="muted">{d}</div></section>))}</div>
  </>);
}
