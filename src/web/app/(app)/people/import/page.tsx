"use client";
import { useRouter } from "next/navigation";
import { useRef, useState } from "react";
import { Banner, Button, NoAccess, PageHead, Steps, Table } from "@/components/ui";
import { Icon } from "@/components/icon";
import { DateField, FormError, TextField } from "@/components/fields";
import { useToast } from "@/components/overlays";
import { useSession } from "@/lib/session";
import { ApiError, api } from "@/lib/api";
import { readCsv, writeCsv } from "@/lib/csv";
import { useAction } from "@/lib/hooks";
import { plural } from "@/lib/format";

type Checked = { row: number; employeeCode: string; status: string; errors: string[]; name: string };
type Result = { totalRows: number; validRows: number; createdRows: number; rows: Checked[] };

/** Which column each problem is about, so it can be corrected beside the message. */
const COLUMNS: [RegExp, string, string][] = [
  [/manager/i, "manager_code", "Manager’s employee code"], [/employee code|appears twice|already belongs/i, "employee_code", "Employee code"], [/joining date/i, "joining_date", "Joining date"],
  [/email|already used/i, "email", "Work email"], [/department/i, "department", "Department"], [/job title/i, "designation", "Job title"], [/^name|name is/i, "full_name", "Name"],
];
const columnOf = (error: string) => COLUMNS.find(([words]) => words.test(error));

export default function ImportPeople() {
  const { can } = useSession();
  const router = useRouter();
  const toast = useToast();
  const picker = useRef<HTMLInputElement>(null);
  const [file, setFile] = useState<{ name: string; rows: string[][] }>();
  const [result, setResult] = useState<Result>();
  const [changed, setChanged] = useState(false);
  const [over, setOver] = useState(false);

  const check = async (rows: string[][]) => { setResult(await api.post<Result>("/employees/import?dryRun=true", writeCsv(rows))); setChanged(false); };
  const open = useAction(async () => {
    const chosen = picker.current?.files?.[0];
    if (!chosen) return;
    if (chosen.size > 5_000_000) throw new ApiError("This file is over 5 MB. Split it into smaller files.", 400);
    if (/\.xlsx?$/i.test(chosen.name)) throw new ApiError("This is an Excel file. In Excel choose Save As, then CSV, and pick that file.", 400);
    const rows = readCsv(await chosen.text());
    if (rows.length < 2) throw new ApiError("This file has no people in it. Download the template to see the columns.", 400);
    setFile({ name: chosen.name, rows });
    await check(rows);
  });
  // Emptied after reading, so choosing the same file again after correcting it counts as a change.
  const pick = async () => { await open.run(); if (picker.current) picker.current.value = ""; };
  const again = useAction(async () => check(file!.rows));
  const good = result?.rows.filter((r) => r.status === "valid") ?? [];
  const bad = result?.rows.filter((r) => r.status === "error") ?? [];
  const save = useAction(async () => {
    const keep = new Set(good.map((r) => r.row));
    const done = await api.post<Result>("/employees/import?dryRun=false", writeCsv(file!.rows.filter((_, i) => i === 0 || keep.has(i + 1))));
    if (!done.createdRows) { setResult(done); throw new ApiError("Nobody was imported. Check the rows again.", 409); }
    toast.done(`${plural(done.createdRows, "person", "people")} imported`);
    router.push("/people");
  });
  if (!can("employee.write")) return <><PageHead title="Import people" back={["/people", "People"]} /><NoAccess /></>;

  const header = file?.rows[0].map((h) => h.trim().toLowerCase()) ?? [];
  const correct = (row: number, column: string, value: string) => {
    const at = header.indexOf(column);
    setChanged(true);
    setFile({ ...file!, rows: file!.rows.map((cells, i) => (i === row - 1 ? header.map((_, c) => (c === at ? value : cells[c] ?? "")) : cells)) });
  };
  const fix = (r: Checked) => {
    const seen = new Set<string>();
    const fields = r.errors.map(columnOf).filter((c): c is [RegExp, string, string] => !!c && r.row > 1 && header.includes(c[1]) && !seen.has(c[1]) && !!seen.add(c[1]));
    if (!fields.length) return <span className="muted">Correct this in the file.</span>;
    return <div className="stack g12 full">{fields.map(([, column, label]) => {
      const value = file!.rows[r.row - 1]?.[header.indexOf(column)] ?? "";
      return column === "joining_date" ? <DateField key={column} label={label} value={/^\d{4}-\d{2}-\d{2}$/.test(value) ? value : ""} onChange={(v) => correct(r.row, column, v)} />
        : <TextField key={column} label={label} type={column === "email" ? "email" : "text"} value={value} onChange={(v) => correct(r.row, column, v)} />;
    })}</div>;
  };
  const problems = (r: Checked) => <div className="stack g4">{r.errors.map((e) => <span key={e}>{e}</span>)}</div>;
  const template = () => void api.download("/employees/import/template", "people-template.csv").catch((e: Error) => toast.failed(e.message));

  return (
    <>
      <PageHead title="Import people" lead="Nothing is saved until you say so." back={["/people", "People"]}><Button kind="second" icon="download" onClick={template}>Download the template</Button></PageHead>
      <Steps steps={["Choose a file", "Check the rows", "Import"]} current={!file || !result ? 1 : save.busy ? 3 : 2} />
      <input ref={picker} type="file" accept=".csv,text/csv" className="sr" tabIndex={-1} aria-label="Choose a CSV file" onChange={() => void pick()} />
      {!file || !result ? (
        <section className={over ? "drop over" : "drop"} style={{ padding: 40 }} onDragOver={(e) => { e.preventDefault(); setOver(true); }} onDragLeave={() => setOver(false)}
          onDrop={(e) => { e.preventDefault(); setOver(false); if (picker.current) { picker.current.files = e.dataTransfer.files; void pick(); } }}>
          <span style={{ color: "var(--link)" }}><Icon name="upload" size={34} /></span><strong className="item">Drop a CSV file here</strong><span className="muted">One row for each person, up to 5 MB</span>
          <Button busy={open.busy} onClick={() => picker.current?.click()}>{open.busy ? "Checking the rows" : "Choose a file"}</Button><FormError action={open} />
        </section>
      ) : (
        <>
          <section className="panel row between" style={{ flexDirection: "row", padding: 20 }}><div className="line g12"><Icon name="document" size={28} /><div className="stack"><strong className="break">{file.name}</strong><span className="muted">{plural(result.totalRows, "row")}</span></div></div>
            <Button kind="quiet" size={44} busy={open.busy} onClick={() => picker.current?.click()}>Choose another file</Button></section>
          <FormError action={open} />
          <div className="grid cols-3"><div className="panel good" style={{ gap: 0, padding: 20 }}><strong className="big" style={{ fontSize: 32 }}>{good.length}</strong><span>ready to import</span></div>
            {bad.length > 0 && <div className="panel problem" style={{ gap: 0, padding: 20 }}><strong className="big" style={{ fontSize: 32 }}>{bad.length}</strong><span>{bad.length === 1 ? "needs" : "need"} a fix</span></div>}</div>
          {bad.length > 0 ? <section className="stack g8"><h2>Fix {bad.length === 1 ? "this row" : `these ${bad.length} rows`}</h2>
            <Table label="Rows to fix" rows={bad} rowKey={(r) => `${r.row}`} columns={[
              { head: "Row", width: "8%", cell: (r) => <strong>{r.row || ""}</strong> }, { head: "Person", width: "24%", cell: (r) => r.name || r.employeeCode || "No name" }, { head: "Problem", width: "34%", cell: problems }, { head: "Correct it here", width: "34%", cell: fix },
            ]} phone={(r) => <div className="stack g8 full"><strong>{r.name || r.employeeCode || "No name"}{r.row > 0 && <span className="muted" style={{ fontWeight: 400 }}>, row {r.row}</span>}</strong>{problems(r)}{fix(r)}</div>} /></section>
            : <Banner tone="good" title="Every row is ready">{plural(good.length, "person", "people")} will be added. You can add salaries and bank details after.</Banner>}
          <FormError action={save} /><FormError action={again} />
          <div className="row g10"><Button busy={save.busy} disabled={!good.length} onClick={() => void save.run()}>{save.busy ? "Importing" : `Import ${plural(good.length, "person", "people")}`}</Button>
            {bad.length > 0 && <Button kind="second" busy={again.busy} disabled={!changed} onClick={() => void again.run()}>{again.busy ? "Checking" : "Check again"}</Button>}</div>
          {changed && <p className="muted">Your corrections count after you check again.</p>}
        </>
      )}
    </>
  );
}
