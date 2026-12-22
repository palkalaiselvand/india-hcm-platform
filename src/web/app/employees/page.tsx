"use client";
import { useEffect, useState } from "react";
import { listEmployees, type Employee } from "../../lib/api";

export default function EmployeesPage() {
  const [items, setItems] = useState<Employee[]>([]);
  const [search, setSearch] = useState("");
  const [message, setMessage] = useState("Loading…");
  async function load(q = search) {
    try { const r = await listEmployees(q); setItems(r.items); setMessage(`${r.total} employees in your workspace`); }
    catch (e) { setMessage(e instanceof Error ? e.message : "Could not load employees."); }
  }
  useEffect(() => { load(""); }, []);
  return (<>
    <h1>Employees</h1><p className="muted">{message}</p>
    <div className="toolbar">
      <input aria-label="Search employees" placeholder="Search name, code or email" value={search}
        onChange={e => setSearch(e.target.value)} onKeyDown={e => e.key === "Enter" && load()} />
      <button className="btn btn-auto" onClick={() => load()}>Search</button>
      <a className="btn btn-auto" href="/employees/import">Import CSV</a>
    </div>
    <div className="grid">
      {items.map(e => (
        <section className="card" key={e.id}>
          <strong>{e.fullName}</strong> <span className="badge">{e.status}</span>
          <div className="muted">{e.employeeCode} · {e.designation}</div>
          <div className="muted">{e.department}{e.location ? ` · ${e.location}` : ""}</div>
          <div className="muted">{e.email}</div>
          {e.managerEmployeeCode && <div className="muted">Reports to {e.managerEmployeeCode}</div>}
        </section>))}
    </div>
    {items.length === 0 && <p className="muted">No employees yet. Import your first CSV to get started.</p>}
  </>);
}
