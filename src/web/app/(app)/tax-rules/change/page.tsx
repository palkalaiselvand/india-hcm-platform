"use client";
import { useRouter } from "next/navigation";
import { useState } from "react";
import { Button, IconButton, Load, NoAccess, PageHead } from "@/components/ui";
import { DateField, FormError, SelectField, TextField } from "@/components/fields";
import { Confirm, useToast } from "@/components/overlays";
import { Impact, Sample } from "@/components/pay/rule-preview";
import { useSession } from "@/lib/session";
import { ApiError, api } from "@/lib/api";
import { useAction, useData, wrong } from "@/lib/hooks";
import { addDays, daysBetween, fullDay, toNumber, todayInIndia, typedRupees } from "@/lib/format";
import type { RulePreview, RulesPage, TaxRules } from "@/lib/types";

/** Each rule someone may change: its fields, and how they are read from and written to the rule set. */
type Kind = "pt" | "pf" | "esi" | "slabs" | "rebate" | "year";
const KINDS: [Kind, string][] = [["pt", "Professional tax in a state"], ["pf", "Provident fund"], ["esi", "ESI"], ["slabs", "Income tax slabs"], ["rebate", "Rebate, standard deduction and cess"], ["year", "Start a new tax year with the same rules"]];
type Num = [keyof TaxRules & string, string, "₹" | "%"];
const NUMBERS: Record<string, Num[]> = {
  pf: [["pfRatePercent", "Employee share", "%"], ["pfEmployerRatePercent", "Employer share", "%"], ["pfWageCeiling", "On basic pay up to", "₹"]],
  esi: [["esiEmployeeRatePercent", "Employee share", "%"], ["esiEmployerRatePercent", "Employer share", "%"], ["esiWageThreshold", "For wages up to", "₹"]],
  "rebate-new": [["newRebateLimit", "No tax up to", "₹"], ["newRebateMax", "Largest rebate", "₹"], ["newStandardDeduction", "Standard deduction", "₹"], ["cessPercent", "Cess on income tax", "%"]],
  "rebate-old": [["oldRebateLimit", "No tax up to", "₹"], ["oldRebateMax", "Largest rebate", "₹"], ["oldStandardDeduction", "Standard deduction", "₹"], ["cessPercent", "Cess on income tax", "%"]],
};
const show = (n: number | null | undefined) => (n === null || n === undefined ? "" : n >= 1000 ? typedRupees(String(n)) : String(n));
/** April to March, the way the API names it. */
const taxYearOf = (date: string) => { const y = Number(date.slice(0, 4)) - (Number(date.slice(5, 7)) < 4 ? 1 : 0); return `${y}-${String((y + 1) % 100).padStart(2, "0")}`; };

export default function ChangeRules() {
  const { can } = useSession();
  const page = useData<RulesPage>("/tax/rules/versions");
  if (!can("tax.propose")) return <><PageHead title="Propose a change" back={["/tax-rules", "Tax rules"]} /><NoAccess /></>;
  return <><PageHead title="Propose a change" lead="Nothing changes until it’s approved. Approved payslips never change." back={["/tax-rules", "Tax rules"]} /><Load from={page} label="tax rules">{(p) => <Editor p={p} />}</Load></>;
}

function rowsFor(kind: Kind, r: TaxRules, state: string, regime: string): string[][] {
  if (kind === "pt") return (r.professionalTaxSlabs?.[state] ?? []).map((s) => [show(s.fromGross), show(s.monthly), show(s.february)]);
  if (kind === "slabs") return (regime === "new" ? r.newRegimeSlabs : r.oldRegimeSlabs).map((s) => [show(s.from), show(s.ratePercent)]);
  return [];
}

function Editor({ p }: { p: RulesPage }) {
  const { can } = useSession();
  const router = useRouter();
  const toast = useToast();
  const base = p.current;
  const today = todayInIndia();
  const nextMonth = addDays(`${today.slice(0, 7)}-28`, 4).slice(0, 7);
  const first = p.versions[0].effectiveFrom;
  const [kind, setKind] = useState<Kind>("pt");
  const [state, setState] = useState(base.states.includes("Karnataka") ? "Karnataka" : base.states[0] ?? "");
  const [newState, setNewState] = useState("");
  const [regime, setRegime] = useState<"new" | "old">("new");
  const [rows, setRows] = useState(() => rowsFor("pt", base, state, "new"));
  const [numbers, setNumbers] = useState<Record<string, string>>({});
  const [from, setFrom] = useState(`${nextMonth}-01` < first ? first : `${nextMonth}-01`);
  const [summary, setSummary] = useState("");
  const [preview, setPreview] = useState<RulePreview>();
  const [sample, setSample] = useState(false);
  const [publishing, setPublishing] = useState(false);
  const adding = state === "+";
  const list = kind === "rebate" ? NUMBERS[`rebate-${regime}`] : NUMBERS[kind] ?? [];
  const start = (k: Kind, s = state, g = regime) => { setKind(k); setState(s); setRegime(g); setRows(rowsFor(k, base, s, g)); setNumbers({}); setPreview(undefined); };
  const touch = <T,>(set: (v: T) => void) => (v: T) => { set(v); setPreview(undefined); };

  const build = (): TaxRules => {
    const read = (text: string, field: string, what = "Enter a number.") => { const n = toNumber(text); if (n === null) throw wrong({ [field]: what }); return n; };
    let next: TaxRules = { ...base, summary: summary.trim(), effectiveFrom: from, financialYear: from ? taxYearOf(from) : base.financialYear };
    for (const [key] of list) next = { ...next, [key]: read(numbers[key] ?? show(base[key] as number), key) };
    if (kind === "pt") {
      const name = adding ? newState.trim() : state;
      if (!name) throw wrong({ newState: "Enter the state’s name." });
      next.professionalTaxSlabs = { ...(base.professionalTaxSlabs ?? {}), [name]: rows.map((r, i) => ({ fromGross: read(r[0], `row${i}`), monthly: read(r[1], `row${i}`), february: r[2]?.trim() ? read(r[2], `row${i}`) : null })) };
    }
    if (kind === "slabs") {
      const slabs = rows.map((r, i) => ({ from: read(r[0], `row${i}`), ratePercent: read(r[1], `row${i}`) })).sort((a, b) => a.from - b.from);
      if (!slabs.length || slabs[0].from !== 0) throw wrong({ row0: "The first slab has to start from 0." });
      const done = slabs.map((s, i) => ({ ...s, to: slabs[i + 1]?.from ?? null }));
      if (regime === "new") next.newRegimeSlabs = done; else next.oldRegimeSlabs = done;
    }
    if (kind === "year" && next.financialYear === base.financialYear) throw wrong({ effectiveFrom: `Choose a date after tax year ${base.financialYear} ends.` });
    return next;
  };
  const look = useAction(async () => setPreview(await api.post<RulePreview>("/tax/rules/preview", build())));
  const send = useAction(async () => {
    if (!summary.trim()) throw wrong({ summary: "Say what changes in one line." });
    await api.post("/tax/rules/propose", build());
    toast.done(`Sent to ${p.approver ?? "your approver"}`); router.push("/tax-rules");
  });
  const f = { ...look.fields, ...send.fields };
  const known = ["effectiveFrom", "summary", "newState", ...list.map((n) => n[0]), ...rows.map((_, i) => `row${i}`)];
  const columns = kind === "pt" ? ["For pay from", "A month", "In February"] : ["Taxable income from", "Rate"];
  const canPublish = !p.approver && can("tax.manage");
  if (p.proposal) return <p>Another change is already waiting for approval. It has to be decided first. <Button kind="quiet" size={44} href="/tax-rules">Open it</Button></p>;
  return (
    <form className="row top g40" onSubmit={send.submit} noValidate>
      <div className="wide-col stack g24">
        <div className="grid cols-2"><SelectField label="What changes?" value={kind} onChange={(v) => start(v as Kind)} options={KINDS} />
          {kind === "pt" && <SelectField label="State" value={state} onChange={(v) => start("pt", v)} options={[...base.states.map((s) => [s, s] as const), ["+", "Another state"]]} />}
          {(kind === "slabs" || kind === "rebate") && <SelectField label="Tax regime" value={regime} onChange={(v) => start(kind, state, v as "new" | "old")} options={[["new", "New regime"], ["old", "Old regime"]]} />}</div>
        {adding && <TextField label="State name" value={newState} onChange={touch(setNewState)} error={f.newState} maxLength={60} />}
        {list.length > 0 && <div className="grid cols-3">{list.map(([key, label, unit]) => <TextField key={key} label={label} inputMode="decimal" prefix={unit === "₹" ? "₹" : undefined} suffix={unit === "%" ? "%" : undefined} value={numbers[key] ?? show(base[key] as number)} onChange={(v) => { setNumbers({ ...numbers, [key]: unit === "₹" ? typedRupees(v) : v }); setPreview(undefined); }} error={f[key]} />)}</div>}
        {(kind === "pt" || kind === "slabs") && <fieldset className="stack g12"><legend className="h3 wide" style={{ marginBottom: 12 }}>{kind === "pt" ? "Bands" : "Slabs"}</legend>
          {rows.map((r, i) => <div key={i} className="stack g4"><div className="line g10" style={{ alignItems: "flex-end" }}>{columns.map((label, c) => <div key={label} className="grow"><TextField label={label} inputMode="decimal" prefix={label === "Rate" ? undefined : "₹"} suffix={label === "Rate" ? "%" : undefined} value={r[c] ?? ""} placeholder={c === 2 ? "Same" : undefined}
              onChange={(v) => { setRows(rows.map((x, at) => (at === i ? columns.map((_, d) => (d === c ? (label === "Rate" ? v : typedRupees(v)) : x[d] ?? "")) : x))); setPreview(undefined); }} /></div>)}
            <IconButton icon="bin" label={`Remove row ${i + 1}`} right onClick={() => { setRows(rows.filter((_, at) => at !== i)); setPreview(undefined); }} /></div>{f[`row${i}`] && <p className="error" role="alert">{f[`row${i}`]}</p>}</div>)}
          {!rows.length && <p className="muted">{kind === "pt" ? "No professional tax in this state." : "No slabs yet."}</p>}
          <div><Button kind="soft" size={44} icon="plus" onClick={() => { setRows([...rows, columns.map(() => "")]); setPreview(undefined); }}>Add a {kind === "pt" ? "band" : "slab"}</Button></div></fieldset>}
        <div className="grid cols-2"><DateField label="Starts on" value={from} min={first} onChange={touch(setFrom)} error={f.effectiveFrom} hint={from && daysBetween(today, from) < 0 ? "This is in the past. Months already approved stay as they are." : `Tax year ${from ? taxYearOf(from) : base.financialYear}`} />
          <TextField label="What changes, in one line" value={summary} onChange={setSummary} error={f.summary} placeholder="Karnataka takes ₹300 in February" maxLength={120} /></div>
        <FormError action={look} fields={known} /><FormError action={send} fields={known} />
        <div className="row g10">{canPublish ? <Button onClick={() => { if (!summary.trim()) void send.run(); else setPublishing(true); }}>Publish version {p.versions[0].version + 1}</Button> : <Button type="submit" busy={send.busy}>{send.busy ? "Sending" : `Send to ${p.approver ? p.approver.split(" ")[0] : "a workspace owner"} for approval`}</Button>}
          <Button kind="second" busy={look.busy} onClick={() => void look.run()}>Check who it affects</Button></div>
      </div>
      <aside className="side-col panel check" aria-live="polite"><h2 className="h3">{preview ? "What it does" : "Check before you send"}</h2>
        {preview ? <><Impact preview={preview} starts={from} /><Button kind="second" size={44} onClick={() => setSample(true)}>Preview on 5 payslips</Button></> : <p>See whose take-home changes, using today’s salaries.</p>}
        <p className="small">Ask your accountant to confirm the new figures. The rule you enter is the rule payroll uses.</p></aside>
      {sample && preview && <Sample preview={preview} onClose={() => setSample(false)} />}
      {publishing && <Confirm title={`Publish version ${p.versions[0].version + 1}?`} yes="Publish rules" busy="Publishing" onClose={() => setPublishing(false)} onYes={async () => { try { await api.put("/tax/rules", build()); } catch (e) { throw new ApiError((e as Error).message, 400); } toast.done("Rules published"); router.push("/tax-rules"); }}>{summary}. It starts on {fullDay(from)}. You’re the only workspace owner, so nobody else has to approve it.</Confirm>}
    </form>
  );
}
