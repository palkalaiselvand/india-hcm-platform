"use client";
import { useState } from "react";
import { Button, Load, PageHead, Switcher, Tag } from "@/components/ui";
import { TextField } from "@/components/fields";
import { Confirm, FormModal, useToast } from "@/components/overlays";
import { Impact, Sample } from "@/components/pay/rule-preview";
import { useFrame } from "@/components/shell";
import { useSession } from "@/lib/session";
import { api } from "@/lib/api";
import { useAction, useData } from "@/lib/hooks";
import { ago, day, firstName, fullDay, rupees, trim } from "@/lib/format";
import type { RulePreview, RulesPage, Slab, TaxRules } from "@/lib/types";

const lakh = (n: number) => trim(n / 1e5, 2);
function slabName(s: Slab) {
  if (s.to === null) return `Above ₹${lakh(s.from)} lakh`;
  return s.from === 0 ? `Up to ₹${lakh(s.to)} lakh` : `₹${lakh(s.from)} to ${lakh(s.to)} lakh`;
}
const percent = (n: number) => `${trim(n, 2)}%`;

export default function TaxRulesPage() {
  const { can } = useSession();
  const page = useData<RulesPage>("/tax/rules/versions");
  const [regime, setRegime] = useState<"new" | "old">("new");
  const [state, setState] = useState("");
  const r = page.data?.current;
  return (
    <>
      <PageHead title="Tax rules" lead={r && `Tax year ${r.financialYear}, version ${r.version}. Every payslip remembers the version it used.`}>
        {can("tax.propose") && !page.data?.proposal && <Button kind="second" icon="edit" href="/tax-rules/change">Propose a change</Button>}
      </PageHead>
      <Load from={page} label="tax rules" rows={6}>{(p) => {
        const rules = p.current;
        const slabs = regime === "new" ? rules.newRegimeSlabs : rules.oldRegimeSlabs;
        const limit = regime === "new" ? rules.newRebateLimit : rules.oldRebateLimit;
        const chosen = state || (rules.states.includes("Karnataka") ? "Karnataka" : rules.states[0]);
        return (
          <>
            {p.proposal && <Proposal p={p} onChanged={page.reload} />}
            <section className="stack g16"><h2>Current rules</h2>
              <ul className="plain grid" style={{ gridTemplateColumns: "repeat(auto-fit, minmax(min(260px, 100%), 1fr))" }}>
                <Rule name="Provident fund" value={`${percent(rules.pfRatePercent)} up to ${rupees(rules.pfWageCeiling)}`} detail={rules.pfRatePercent === rules.pfEmployerRatePercent ? "Employee and employer each" : `Employer pays ${percent(rules.pfEmployerRatePercent)}`} foot={`Since ${fullDay(rules.effectiveFrom)}`} />
                <Rule name="ESI" value={`${percent(rules.esiEmployeeRatePercent)} and ${percent(rules.esiEmployerRatePercent)}`} detail={`For wages up to ${rupees(rules.esiWageThreshold)}${rules.esiRoundUp ? ", rounded up" : ""}`} foot="Employee and employer share" />
                <PtRule rules={rules} state={chosen} onChange={setState} />
                <Rule name="Health and education cess" value={percent(rules.cessPercent)} detail="On income tax" foot={`Tax year ${rules.financialYear}`} />
              </ul></section>
            <div className="row top g40">
              <section className="stack g8" style={{ flex: "3 1 440px" }}><div className="row between g12"><h2>Income tax slabs</h2><Switcher label="Tax regime" value={regime} onChange={setRegime} options={[["new", "New regime"], ["old", "Old regime"]]} /></div>
                <div className="table-wrap"><table className="table" aria-label="Income tax slabs"><thead><tr><th scope="col">Taxable income</th><th scope="col" className="r">Rate</th></tr></thead><tbody>{slabs.map((s) => <tr key={s.from}><th scope="row">{slabName(s)}</th><td className="r">{s.ratePercent ? percent(s.ratePercent) : "Nil"}</td></tr>)}</tbody></table></div>
                <p className="muted">No tax up to ₹{lakh(limit)} lakh of taxable income.{regime === "new" && rules.newRebateMarginalRelief && ` Just above it, tax is limited to the amount over ₹${lakh(limit)} lakh.`} The first {rupees(regime === "new" ? rules.newStandardDeduction : rules.oldStandardDeduction)} of salary is not taxed.</p></section>
              <section className="stack g8" style={{ flex: "2 1 320px" }}><h2>History</h2>
                <ol className="plain stack">{p.versions.map((v) => <li key={v.version} className="stack g2" style={{ padding: "16px 0", borderTop: "1px solid var(--line)" }}><span className="line between g12"><strong>Version {v.version}</strong><span className="small muted">{fullDay(v.effectiveFrom)}</span></span><span>{v.summary || `Tax year ${v.financialYear}`}</span>
                  <span className="small muted">{v.publishedByName ? (v.publishedByName === v.approvedByName ? `Published by ${v.publishedByName}` : `${v.publishedByName}, approved by ${v.approvedByName}`) : "Came with India HCM"}</span></li>)}</ol></section>
            </div>
          </>
        );
      }}</Load>
    </>
  );
}

function Rule({ name, value, detail, foot, children }: { name: string; value: string; detail: string; foot: string; children?: React.ReactNode }) {
  return <li className="panel" style={{ gap: 6, padding: 20 }}><span className="semi">{name}</span><strong className="wide num" style={{ fontSize: 26, lineHeight: 1.25 }}>{value}</strong><span>{detail}</span><span className="small muted">{foot}</span>{children}</li>;
}

function PtRule({ rules, state, onChange }: { rules: TaxRules; state: string; onChange: (state: string) => void }) {
  const slabs = rules.professionalTaxSlabs?.[state] ?? (rules.professionalTaxMonthlyByState[state] ? [{ fromGross: 0, monthly: rules.professionalTaxMonthlyByState[state], february: null }] : []);
  const top = slabs.at(-1);
  const says = !top ? "None" : slabs.length > 1 ? `Up to ${rupees(top.monthly)} a month` : `${rupees(top.monthly)} a month`;
  return <Rule name={`Professional tax, ${state}`} value={says} detail={!top ? "This state doesn’t charge it" : slabs.length > 1 ? `${slabs.length} bands, from ${rupees(slabs[0].fromGross)}` : top.fromGross ? `For pay of ${rupees(top.fromGross)} or more` : "For everyone"} foot={top?.february ? `${rupees(top.february)} in February` : "Same every month"}>
    <span className="select"><select aria-label="State" value={state} onChange={(e) => onChange(e.target.value)}>{rules.states.map((s) => <option key={s}>{s}</option>)}</select></span></Rule>;
}

function Proposal({ p, onChanged }: { p: RulesPage; onChanged: () => Promise<void> }) {
  const { can } = useSession();
  const { recount } = useFrame();
  const toast = useToast();
  const it = p.proposal!;
  const [preview, setPreview] = useState<RulePreview>();
  const [open, setOpen] = useState<"sample" | "approve" | "decline" | "withdraw">();
  const [note, setNote] = useState("");
  const load = useAction(async () => setPreview(await api.post<RulePreview>("/tax/rules/preview", it.rules)));
  const decide = async (decision: string) => { await api.post(`/changes/${it.id}/decision`, { decision, note }); await onChanged(); recount(); toast.done(decision === "Approved" ? "Rules published" : "Change declined"); };
  const decline = useAction(async () => { await decide("Rejected"); setOpen(undefined); });
  return (
    <section className="panel check" style={{ gap: 20 }}><div className="row top between g16"><div className="stack g4 grow-260"><h2>{it.title}</h2><p className="measure">{it.detail}. Asked by {it.requestedByName}, {ago(it.requestedAt).toLowerCase()}.</p></div><Tag tone="grey">{it.canDecide ? "Needs your approval" : `Waiting${p.approver ? ` for ${firstName(p.approver)}` : ""}`}</Tag></div>
      {preview ? <Impact preview={preview} starts={it.rules.effectiveFrom} /> : <Impact starts={it.rules.effectiveFrom} preview={undefined} />}
      <div className="row g10">
        {it.canDecide && <Button onClick={() => setOpen("approve")}>Approve</Button>}
        {can("tax.propose") && <Button kind="second" busy={load.busy} onClick={() => { if (preview) setOpen("sample"); else void load.run().then((ok) => ok && setOpen("sample")); }}>Preview on 5 payslips</Button>}
        {it.canDecide && <Button kind="risky" onClick={() => setOpen("decline")}>Decline</Button>}{it.mine && <Button kind="quiet" onClick={() => setOpen("withdraw")}>Withdraw</Button>}
      </div>
      {open === "sample" && preview && <Sample preview={preview} onClose={() => setOpen(undefined)} />}
      {open === "approve" && <Confirm title={`Publish version ${p.versions[0].version + 1}?`} yes="Publish rules" busy="Publishing" onClose={() => setOpen(undefined)} onYes={() => decide("Approved")}>{it.title}. Payrolls from {day(it.rules.effectiveFrom)} use these rules. Payslips already approved don’t change.</Confirm>}
      {open === "withdraw" && <Confirm title="Withdraw this change?" yes="Withdraw" busy="Withdrawing" no="Keep it" onClose={() => setOpen(undefined)} onYes={async () => { await api.post(`/changes/${it.id}/withdraw`); await onChanged(); toast.done("Change withdrawn"); }}>The rules stay as they are. You can propose it again.</Confirm>}
      {open === "decline" && <FormModal title="Decline this change?" onClose={() => setOpen(undefined)} action={decline} submit="Decline" busy="Declining" fields={["note"]}><TextField label="What should change?" value={note} onChange={setNote} hint={`${it.requestedByName} sees this`} error={decline.fields.note} maxLength={300} autoFocus /></FormModal>}
    </section>
  );
}
