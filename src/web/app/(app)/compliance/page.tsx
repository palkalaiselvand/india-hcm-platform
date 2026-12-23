"use client";
import { useState } from "react";
import { Banner, Button, IconButton, Load, PageHead, State, Switcher, Table, Tag, type Tone } from "@/components/ui";
import { DateField, FormError, PersonField, SelectField, TextField, type PersonOption } from "@/components/fields";
import { Drawer, useToast } from "@/components/overlays";
import { Icon, type IconName } from "@/components/icon";
import { useSession } from "@/lib/session";
import { api } from "@/lib/api";
import { useAction, useData } from "@/lib/hooks";
import { day, fullDay, month, plain, plural, rupees, todayInIndia } from "@/lib/format";
import type { Run } from "@/lib/types";

type Filing = { kind: string; period: string; title: string; detail: string; due: string; amount: number; people: number; status: string; runId: string | null; filedOn: string | null; reference: string; filedBy: string; missing: { employeeCode: string; name: string }[] };
type View = "upcoming" | "filed" | "registers" | "form";
const NUMBER: Record<string, string> = { PF: "UAN", TDS: "PAN", "TDS-RETURN": "PAN" };

export default function Compliance() {
  const { can } = useSession();
  const reads = can("payroll.read");
  const filings = useData<Filing[]>(reads ? "/compliance/filings" : null);
  const runs = useData<Run[]>(reads ? "/payroll/runs" : null);
  const [view, setView] = useState<View>("upcoming");
  const [open, setOpen] = useState<Filing>();
  const save = useSaver();
  const all = filings.data ?? [];
  const waiting = all.filter((f) => f.status !== "Filed");
  const late = waiting.filter((f) => f.status === "Overdue");
  const next = waiting.find((f) => f.status !== "Overdue");
  const final = (runs.data ?? []).filter((r) => !r.duplicate && ["Approved", "Paid"].includes(r.status)).sort((a, b) => b.month.localeCompare(a.month));
  const certificate = todayInIndia() >= "2026-04-01" ? "Form 130" : "Form 16";
  const title = !filings.data ? "Compliance" : late.length ? `${plural(late.length, "filing")} overdue` : "Nothing is overdue";
  return (
    <>
      <PageHead title={title} lead={filings.data && (next ? `Your next filing is due on ${day(next.due)}: ${next.title.charAt(0).toLowerCase()}${next.title.slice(1)}.` : "Filings show up here once payroll has run.")}>
        {final[0] && <Button kind="second" icon="download" busy={save.busy === "all"} onClick={() => void save.registers(final[0])}>Download registers</Button>}
      </PageHead>
      {reads && <Switcher label="Compliance views" value={view} onChange={setView} options={[["upcoming", "Upcoming"], ["filed", "Filed"], ["registers", "Registers"], ["form", certificate]]} />}
      {!reads ? null : view === "registers" ? <Registers runs={final} save={save} /> : view === "form" ? <Certificate name={certificate} /> : (
        <Load from={filings} label="filings">{() => {
          const rows = view === "filed" ? all.filter((f) => f.status === "Filed").reverse() : waiting;
          if (!rows.length) return <State icon="shield" tone="good" title={view === "filed" ? "Nothing filed yet" : "Nothing to file"}>{view === "filed" ? "Mark a filing as done and it moves here." : "Filings show up here once payroll has run."}</State>;
          return <ul className="lines">{rows.map((f) => <li key={f.kind + f.period}><DateBlock date={f.due} /><div className="stack grow-260"><strong className="item">{f.title}</strong><span className="muted">{says(f)}</span></div><FilingTag f={f} />
            {f.missing.length > 0 && f.status !== "Filed" ? <Button size={44} onClick={() => setOpen(f)}>Fix {plural(f.missing.length, "person", "people")}</Button> : <Button kind="second" size={44} label={`View details: ${f.title}`} onClick={() => setOpen(f)}>View details</Button>}</li>)}</ul>;
        }}</Load>
      )}
      <Reports runs={final} save={save} />
      {open && <Details f={open} onClose={() => setOpen(undefined)} onChanged={filings.reload} save={save} />}
    </>
  );
}

const says = (f: Filing) => (f.kind === "TDS-RETURN" ? f.detail : `${rupees(f.amount)} for ${plural(f.people, "person", "people")}${f.detail ? ` in ${f.detail}` : ""}`);
export function DateBlock({ date }: { date: string }) {
  return <span className="stack" style={{ alignItems: "center", width: 64, padding: "8px 0", borderRadius: 12, background: "var(--mist)", flex: "0 0 auto" }}><strong className="num" style={{ fontSize: 20, lineHeight: 1.25 }}>{Number(date.slice(8, 10))}</strong><span className="small">{month(date, false).slice(0, 3)}</span></span>;
}
function FilingTag({ f }: { f: Filing }) {
  if (f.status !== "Filed" && f.status !== "Overdue" && f.missing.length) return <Tag tone="check">{plural(f.missing.length, NUMBER[f.kind])} missing</Tag>;
  const [tone, text]: [Tone, string] = f.status === "Filed" ? ["good", `Done ${day(f.filedOn!)}`] : f.status === "Overdue" ? ["problem", "Overdue"] : f.status === "AfterPayroll" ? ["grey", "After payroll"] : ["good", f.kind === "TDS-RETURN" ? "Ready to check" : "Ready to pay"];
  return <Tag tone={tone} icon={f.status === "Overdue" ? "warning" : undefined}>{text}</Tag>;
}

type Saver = { busy: string; file: (name: string, path: string, fallback: string) => Promise<void>; registers: (run: Run) => Promise<void> };
const REGISTERS: [string, string][] = [["pf", "PF"], ["esi", "ESI"], ["pt", "Professional tax"], ["tds", "TDS"]];
function useSaver(): Saver {
  const toast = useToast();
  const [busy, setBusy] = useState("");
  const work = async (key: string, done: string, run: () => Promise<unknown>) => { setBusy(key); try { await run(); toast.saved(done); } catch (e) { toast.failed((e as Error).message); } finally { setBusy(""); } };
  return {
    busy, file: (name, path, fallback) => work(name, `${name} downloaded`, () => api.download(path, fallback)),
    registers: (run) => work("all", `Four registers for ${run.label} downloaded`, async () => { for (const [key] of REGISTERS) await api.download(`/compliance/${run.id}/registers/${key}.csv`, `${key}-${run.month}.csv`); }),
  };
}

function Details({ f, onClose, onChanged, save }: { f: Filing; onClose: () => void; onChanged: () => Promise<void>; save: Saver }) {
  const { can } = useSession();
  const toast = useToast();
  const [reference, setReference] = useState("");
  const [filedOn, setFiledOn] = useState(todayInIndia());
  const file = useAction(async () => { await api.post("/compliance/filings", { kind: f.kind, period: f.period, reference, filedOn }); await onChanged(); toast.done("Marked as done"); onClose(); });
  const acts = can("payroll.prepare", "payroll.approve");
  const register = { TDS: "tds", PF: "pf", ESI: "esi", PT: "pt" }[f.kind];
  const what = NUMBER[f.kind];
  return (
    <Drawer title={f.title} onClose={onClose}>
      <dl className="pairs">{([["Amount", rupees(f.amount)], ["People", String(f.people)], ["Due", fullDay(f.due)], ...(f.detail ? [["For", f.detail]] : []), ...(f.filedOn ? [["Done on", fullDay(f.filedOn)], ["Reference", f.reference], ["By", f.filedBy]] : [])] as [string, string][]).map(([name, value]) => <div key={name}><dt className="muted">{name}</dt><dd>{value}</dd></div>)}</dl>
      {f.missing.length > 0 && f.status !== "Filed" && <section className="panel check" style={{ gap: 8, padding: 20 }}><strong>{f.missing.length === 1 ? `This person has no ${what}` : `These people have no ${what}`}</strong><ul className="plain stack">{f.missing.map((m) => <li key={m.employeeCode} className="line between g12"><span>{m.name}, {m.employeeCode}</span><a className="link" href={`/people?search=${encodeURIComponent(m.employeeCode)}`} aria-label={`Open ${m.name}`}>Open</a></li>)}</ul><p className="small">Add it under Pay details on their profile. It counts here straight away.</p></section>}
      {f.runId && register && <Button kind="second" icon="download" busy={save.busy === "Register"} onClick={() => void save.file("Register", `/compliance/${f.runId}/registers/${register}.csv`, `${register}.csv`)}>Download the register</Button>}
      {f.kind === "PF" && f.status !== "AfterPayroll" && acts && <Button kind="second" icon="download" busy={save.busy === "PF return"} onClick={() => void save.file("PF return", `/compliance/${f.runId}/pf-return`, "pf-return.txt")}>Download the return file</Button>}
      {f.status === "AfterPayroll" ? <Banner tone="info" title="Not final yet">The amount can change until this payroll is approved{f.kind === "TDS-RETURN" && " and the quarter ends"}.</Banner>
        : f.status !== "Filed" && acts && <form className="stack g16" onSubmit={file.submit} noValidate><h3>Done?</h3>
          <TextField label="Challan or acknowledgement number" value={reference} onChange={setReference} error={file.fields.reference} maxLength={80} /><DateField label="Paid or filed on" value={filedOn} max={todayInIndia()} onChange={setFiledOn} error={file.fields.filedOn} />
          <FormError action={file} fields={["reference", "filedOn"]} /><Button type="submit" busy={file.busy}>{file.busy ? "Saving" : "Mark as done"}</Button><p className="small muted">You pay and file on the government’s website. India HCM keeps the record.</p></form>}
    </Drawer>
  );
}

type Registers = {
  pfRegister: { employeeCode: string; name: string; uan: string; pfWage: number; employeePf: number; employerPf: number; employerEps: number }[]; esiRegister: { employeeCode: string; name: string; wages: number; employeeEsi: number; employerEsi: number }[];
  ptRegister: { employeeCode: string; name: string; state: string; amount: number }[]; tdsRegister: { employeeCode: string; name: string; gross: number; tds: number; regime: string; projectedAnnualTax: number }[];
};
function Registers({ runs, save }: { runs: Run[]; save: Saver }) {
  const [runId, setRunId] = useState("");
  const [which, setWhich] = useState("pf");
  const run = runs.find((r) => r.id === runId) ?? runs[0];
  const data = useData<Registers>(run ? `/compliance/${run.id}/registers` : null);
  if (!run) return <State icon="document" title="No registers yet">They’re made from approved payrolls.</State>;
  const tables = (d: Registers): Record<string, [string[], (string | number)[][]]> => ({
    pf: [["Person", "UAN", "PF wage", "Employee", "Employer pension", "Employer PF"], d.pfRegister.map((r) => [r.name, r.uan ? `Ending ${r.uan}` : "Missing", r.pfWage, r.employeePf, r.employerEps, r.employerPf - r.employerEps])],
    esi: [["Person", "Wages", "Employee", "Employer"], d.esiRegister.map((r) => [r.name, r.wages, r.employeeEsi, r.employerEsi])],
    pt: [["Person", "State", "Amount"], d.ptRegister.map((r) => [r.name, r.state, r.amount])], tds: [["Person", "Regime", "Gross", "Tax this month", "Tax this year"], d.tdsRegister.map((r) => [r.name, r.regime, r.gross, r.tds, r.projectedAnnualTax])],
  });
  return (
    <section className="stack g16"><div className="row between g12" style={{ alignItems: "flex-end" }}><div className="row g12" style={{ alignItems: "flex-end" }}><SelectField label="Month" value={run.id} onChange={setRunId} options={runs.map((r) => [r.id, r.label])} /><SelectField label="Register" value={which} onChange={setWhich} options={REGISTERS} /></div>
        <Button kind="second" size={44} icon="download" busy={save.busy === "Register"} onClick={() => void save.file("Register", `/compliance/${run.id}/registers/${which}.csv`, `${which}-${run.month}.csv`)}>Export</Button></div>
      <Load from={data} label="the register">{(d) => { const [heads, rows] = tables(d)[which]; const money = (v: string | number) => (typeof v === "number" ? plain(v) : v);
        return rows.length ? <Table label="Register" rows={rows} rowKey={(r) => r.join("|")} columns={heads.map((head, i) => ({ head, right: rows.every((r) => typeof r[i] === "number"), cell: (r: (string | number)[]) => (i === 0 ? <strong>{r[0]}</strong> : money(r[i])) }))}
          phone={(r) => <><span className="stack grow"><strong>{r[0]}</strong><span className="small muted">{heads.slice(1, -1).map((h, i) => `${h} ${money(r[i + 1])}`).join(", ")}</span></span><strong className="num">{money(r.at(-1)!)}</strong></>} /> : <State icon="document" title="Nobody in this register">Nobody had this deduction in {run.label}.</State>; }}</Load></section>
  );
}

type Form = { form: string; employeeName: string; panEnding: string; taxYear: string; regime: string; months: number; grossSalary: number; professionalTax: number; providentFund: number; taxableIncome: number; taxPayable: number; tdsDeducted: number; balance: number; quarters: { quarter: string; paid: number; tds: number }[]; missing: string[]; note: string };
function Certificate({ name }: { name: string }) {
  const [person, setPerson] = useState<PersonOption | null>(null);
  const now = Number(todayInIndia().slice(0, 4)) - (todayInIndia().slice(5, 7) < "04" ? 1 : 0);
  const [year, setYear] = useState(String(now));
  const form = useData<Form>(person ? `/compliance/form130/${encodeURIComponent(person.employeeCode)}?taxYear=${year}` : null);
  const label = (y: number) => `${y}-${String((y + 1) % 100).padStart(2, "0")}`;
  return (
    <section className="stack g16"><div className="grid cols-2"><PersonField label="Person" value={person} onChange={setPerson} /><SelectField label="Tax year" value={year} onChange={setYear} options={[now, now - 1, now - 2].map((y) => [String(y), label(y)])} /></div>
      {!person ? <State icon="document" title={`Check someone’s ${name}`}>Choose a person to see their salary, tax and what is still missing.</State> : form.error?.status === 404 ? <State icon="document" tone="info" title="Nothing for that year">{form.error.message}</State> : <Load from={form} label={name}>{(f) => <>
        {f.missing.length > 0 && <Banner tone="check" title="Not complete yet">Missing: {f.missing.join(", ").replace(/^\w/, (c) => c.toLowerCase())}.</Banner>}
        <div className="row top g40"><section className="wide-col stack g8"><h2>{f.form} for {f.employeeName}, {f.taxYear}</h2><dl className="pairs">{([["Salary paid", f.grossSalary], ["Provident fund", f.providentFund], ["Professional tax", f.professionalTax], ["Taxable income", f.taxableIncome], ["Tax on it", f.taxPayable], ["Tax deducted", f.tdsDeducted]] as [string, number][]).map(([k, v]) => <div key={k}><dt>{k}</dt><dd>{rupees(v)}</dd></div>)}<div className="total"><dt>{f.balance >= 0 ? "Still to deduct" : "Deducted too much"}</dt><dd>{rupees(Math.abs(f.balance))}</dd></div></dl></section>
          <section className="side-col stack g8"><h2>By quarter</h2><dl className="pairs">{f.quarters.map((q) => <div key={q.quarter}><dt className="stack">{q.quarter}<span className="small muted">Paid {rupees(q.paid)}</span></dt><dd>{rupees(q.tds)}</dd></div>)}</dl></section></div>
        <p className="muted">{f.note}</p></>}</Load>}</section>
  );
}

function Reports({ runs, save }: { runs: Run[]; save: Saver }) {
  const { can } = useSession();
  const last = runs[0];
  const files: [string, string, IconName, string | undefined][] = [
    ["Salary register", last ? `CSV, ${last.label}` : "", "rupee", last && can("payroll.read") ? `/reports/payroll/${last.id}.csv` : undefined], ["Employee list", "CSV, today", "people", can("employee.read") ? "/reports/employees.csv" : undefined], ["Leave summary", "CSV, all requests", "calendar", can("employee.read") ? "/reports/leave.csv" : undefined],
    ["Expense report", "CSV, all claims", "receipt", can("employee.read") ? "/reports/expenses.csv" : undefined], ["Payroll journal", last ? `For your accounts team, ${last.label}` : "", "chart", last && can("payroll.read") ? `/reports/journal/${last.id}.csv` : undefined], ["Audit log", "Who changed what", "shield", can("audit.read") ? "/reports/audit.csv" : undefined],
  ];
  return <section className="stack g16"><h2>Reports people ask for</h2><ul className="plain grid" style={{ gridTemplateColumns: "repeat(auto-fit, minmax(min(320px, 100%), 1fr))", gap: 12 }}>{files.filter((f) => f[3]).map(([name, detail, icon, path]) => (
    <li key={name} className="line g12" style={{ padding: 16, borderRadius: 16, background: "var(--mist)" }}><span className="line" style={{ color: "var(--link)" }}><Icon name={icon} size={24} /></span><span className="stack grow"><strong>{name}</strong><span className="small muted">{detail}</span></span><IconButton icon={save.busy === name ? "working" : "download"} label={`Download ${name.toLowerCase()}`} right onClick={() => void save.file(name, path!, "report.csv")} /></li>))}</ul></section>;
}
