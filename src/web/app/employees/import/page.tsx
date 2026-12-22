"use client";
import { useState } from "react";
import { importEmployees } from "../../../lib/api";

const SAMPLE = `employee_code,full_name,email,department,designation,joining_date,phone,location,manager_code,employment_type,grade
EMP-001,Asha Raman,asha@company.in,Engineering,Senior Engineer,2024-04-01,9876543210,Bengaluru,,FullTime,L3`;

export default function ImportPage() {
  const [csv, setCsv] = useState(SAMPLE);
  const [result, setResult] = useState<Awaited<ReturnType<typeof importEmployees>> | null>(null);
  const [message, setMessage] = useState("");
  async function run(dryRun: boolean) {
    setMessage("");
    try { setResult(await importEmployees(csv, dryRun)); }
    catch (e) { setMessage(e instanceof Error ? e.message : "Import failed."); }
  }
  return (<>
    <h1>Import employees</h1>
    <p className="muted">Paste CSV or choose a file. Always validate first — dry-run writes nothing,
      commit creates only valid rows and reports every error by row.</p>
    <div className="field"><label htmlFor="file">CSV file</label>
      <input id="file" type="file" accept=".csv,text/csv" onChange={async e => {
        const f = e.target.files?.[0]; if (f) setCsv(await f.text()); }} /></div>
    <div className="field"><label htmlFor="csv">CSV content</label>
      <textarea id="csv" rows={10} value={csv} onChange={e => setCsv(e.target.value)} /></div>
    <div className="toolbar">
      <button className="btn btn-auto" onClick={() => run(true)}>Validate (dry-run)</button>
      <button className="btn btn-auto" onClick={() => run(false)}>Commit import</button>
    </div>
    {message && <p className="error" role="alert">{message}</p>}
    {result && (<section className="card">
      <strong>{result.dryRun ? "Validation" : "Import"} result:</strong>{" "}
      {result.validRows}/{result.totalRows} valid, {result.createdRows} created.
      <ul>{result.rows.map(r => (
        <li key={r.row}>Row {r.row} {r.employeeCode || "(no code)"} — {r.status}
          {r.errors.length > 0 && <span className="error">: {r.errors.join("; ")}</span>}</li>))}
      </ul></section>)}
  </>);
}
