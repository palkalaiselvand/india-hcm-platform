"use client";
import { useState } from "react";
import { Banner, Button, Load, State, Table } from "@/components/ui";
import { DateField, MoneyField, RadioField, SelectField } from "@/components/fields";
import { Confirm, FormModal, useToast } from "@/components/overlays";
import { PayDetailsPanel } from "./pay-details";
import { useSession } from "@/lib/session";
import { api } from "@/lib/api";
import { useAction, useData, wrong } from "@/lib/hooks";
import { firstName, fullDay, month, rupees, toNumber, todayInIndia, trim, typedRupees } from "@/lib/format";
import type { ChangeResult, EmployeeDetail, PersonPay, Salary } from "@/lib/types";

export function PayTab({ person }: { person: EmployeeDetail }) {
  const { me, can } = useSession();
  const pay = useData<PersonPay>(`/employees/${person.id}/pay`);
  const [open, setOpen] = useState<"salary" | "tax" | "withdraw">();
  const own = me.employeeCode === person.employeeCode;
  const canChange = can("salary.write") && !own && person.status !== "Exited";
  return (
    <Load from={pay} label="pay">{(p) => (
      <>
        <div className="row top g24">
          {p.current ? <Current salary={p.current} waiting={p.waiting?.detail} action={canChange && !p.waiting && <div className="row g10"><Button size={44} onClick={() => setOpen("salary")}>Revise salary</Button><Button kind="quiet" size={44} onClick={() => setOpen("tax")}>Tax details</Button></div>}
            undo={p.waiting && p.waiting.requestedByName === me.fullName && <Button kind="second" size={44} onClick={() => setOpen("withdraw")}>Withdraw</Button>} />
            : <div className="wide-col"><State icon="rupee" tone="check" title="No salary yet" action={canChange && <Button size={44} onClick={() => setOpen("salary")}>Set salary</Button>}>{firstName(person.fullName)} can’t be paid until you set one.</State></div>}
          <div className="side-col"><PayDetailsPanel details={p.payDetails} salary={p.current} name={person.fullName} savePath={`/employees/${person.id}/pay-details`} revealPath={can("paydetails.manage") ? `/employees/${person.id}/pay-details/reveal` : undefined} canEdit={can("paydetails.manage") && !own} onChanged={pay.reload} /></div>
        </div>
        {p.history.length > 0 && <History rows={p.history} />}
        {open === "salary" && <Revise person={person} pay={p} onClose={() => setOpen(undefined)} onSaved={pay.reload} />}
        {open === "tax" && p.current && <TaxDetails person={person} current={p.current} states={p.rules?.states ?? []} onClose={() => setOpen(undefined)} onSaved={pay.reload} />}
        {open === "withdraw" && p.waiting && <Confirm title="Withdraw this change?" yes="Withdraw" busy="Withdrawing" no="Keep it" onClose={() => setOpen(undefined)} onYes={async () => { await api.post(`/changes/${p.waiting!.id}/withdraw`); await pay.reload(); }}>{p.waiting.detail}</Confirm>}
      </>
    )}</Load>
  );
}

const PARTS = [["Basic", "monthlyBasic", "var(--brand)"], ["HRA", "monthlyHra", "var(--marigold)"], ["Allowances", "monthlyAllowances", "#3e7cb8"]] as const;
function Current({ salary: s, waiting, action, undo }: { salary: Salary; waiting?: string; action: React.ReactNode; undo: React.ReactNode }) {
  const share = (s.monthlyBasic / s.monthlyGross) * 100;
  return (
    <section className="panel g20" style={{ flex: "3 1 440px", gap: 20 }}>
      <div className="row between g12"><div className="stack g2"><h2>{rupees(s.monthlyGross)} a month</h2><p className="muted">Since {fullDay(s.effectiveFrom)}, {rupees(s.monthlyGross * 12)} a year</p></div>{action}</div>
      <div><div className="split" aria-hidden="true">{PARTS.map(([name, key, colour]) => s[key] > 0 && <span key={name} style={{ flex: s[key], background: colour }} />)}</div>
        <dl className="grid" style={{ gridTemplateColumns: "repeat(3, minmax(0, 1fr))", gap: 12, paddingTop: 12 }}>{PARTS.map(([name, key, colour]) => <div key={name}><dt className="line g8 muted"><span className="key" style={{ background: colour }} />{name}</dt><dd className="item num">{rupees(s[key])}</dd></div>)}</dl></div>
      {waiting && <Banner tone="check" title="A change is waiting for approval" action={undo}>{waiting}</Banner>}
      {share >= 50 ? <Banner tone="good" title={`Basic is ${trim(share, 0)}% of pay`}>This meets the labour code wage rule.</Banner> : <Banner tone="check" title={`Basic is ${trim(share, 0)}% of pay`}>The labour code asks for at least 50%. The next revision can fix this.</Banner>}
    </section>
  );
}

function History({ rows }: { rows: Salary[] }) {
  const change = (s: Salary) => {
    const before = rows[rows.indexOf(s) + 1];
    if (!before) return "";
    const percent = ((s.monthlyGross - before.monthlyGross) / before.monthlyGross) * 100;
    return percent === 0 ? "No change" : `${percent > 0 ? "+" : "−"}${trim(Math.abs(percent), 1)}%`;
  };
  return (
    <section className="stack g8"><h2>Salary history</h2><p className="muted">A change adds a new line. Old salaries are never overwritten.</p>
      <Table label="Salary history" rows={rows} rowKey={(s) => s.id} columns={[
        { head: "From", cell: (s) => <strong>{fullDay(s.effectiveFrom)}</strong> }, { head: "Monthly pay", right: true, cell: (s) => rupees(s.monthlyGross) }, { head: "Change", right: true, cell: change },
        { head: "Reason", cell: (s) => s.reason }, { head: "Approved by", cell: (s) => s.approvedByName },
      ]} phone={(s) => <><span className="stack"><strong>{fullDay(s.effectiveFrom)}</strong><span className="small muted">{s.reason}{change(s) && `, ${change(s)}`}</span></span><strong className="num">{rupees(s.monthlyGross)}</strong></>} />
    </section>
  );
}

const nextMonth = () => { const [y, m] = todayInIndia().split("-").map(Number); return m === 12 ? `${y + 1}-01-01` : `${y}-${String(m + 1).padStart(2, "0")}-01`; };
const after = (toast: ReturnType<typeof useToast>, result: ChangeResult, saved: string) => (result.applied ? toast.saved(saved) : toast.done("Sent for approval. The current pay stays until then."));

function Revise({ person, pay, onClose, onSaved }: { person: EmployeeDetail; pay: PersonPay; onClose: () => void; onSaved: () => Promise<void> }) {
  const first = pay.history.length === 0;
  const toast = useToast();
  const [amount, setAmount] = useState(pay.current ? typedRupees(String(pay.current.monthlyGross)) : "");
  const [from, setFrom] = useState(first ? person.joiningDate : nextMonth());
  const [reason, setReason] = useState("Yearly review");
  const [state, setState] = useState("");
  const [regime, setRegime] = useState<"New" | "Old">("New");
  const monthly = toNumber(amount);
  const save = useAction(async () => {
    if (!monthly) throw wrong({ monthlyBasic: "Enter the monthly pay." });
    const result = await api.post<ChangeResult>("/payroll/salaries", { employeeCode: person.employeeCode, monthlyPay: monthly, effectiveFrom: from || null, ...(first ? { regime, state: state || null } : { reason }) });
    await onSaved(); onClose(); after(toast, result, first ? "Salary set" : "Salary changed");
  });
  const f = save.fields;
  return (
    <FormModal title={`${first ? "Set" : "Revise"} ${firstName(person.fullName)}’s salary`} onClose={onClose} action={save} submit={first ? "Set salary" : "Send for approval"} busy="Sending" fields={["monthlyBasic", "effectiveFrom", "reason", "state", "regime"]}>
      <div className="grid" style={{ gridTemplateColumns: "repeat(auto-fit, minmax(min(180px, 100%), 1fr))" }}>
        <MoneyField label={first ? "Monthly pay" : "New monthly pay"} value={amount} onChange={setAmount} error={f.monthlyBasic} hint={monthly ? `${rupees(monthly * 12)} a year` : "Before any deductions"} autoFocus />
        <DateField label="Starts on" value={from} onChange={setFrom} error={f.effectiveFrom} />
      </div>
      {first ? <><SelectField label="State for professional tax" value={state} onChange={setState} options={pay.rules?.states ?? []} placeholder={person.location ? `Same as ${person.location}` : "Choose a state"} error={f.state} /><RadioField label="Tax regime" value={regime} onChange={setRegime} options={[["New", "New"], ["Old", "Old"]]} inline /></>
        : <SelectField label="Reason" value={reason} onChange={setReason} options={["Yearly review", "Promotion", "Correction"]} error={f.reason} />}
      <Banner tone="info" title={first ? "Split as 50% basic, 20% HRA, 30% allowances" : "A second person approves this"}>{from ? `It joins payroll from ${month(from)}.` : "Choose when it starts."}</Banner>
    </FormModal>
  );
}

function TaxDetails({ person, current, states, onClose, onSaved }: { person: EmployeeDetail; current: Salary; states: string[]; onClose: () => void; onSaved: () => Promise<void> }) {
  const toast = useToast();
  const [state, setState] = useState(current.state);
  const [regime, setRegime] = useState(current.regime as "New" | "Old");
  const [deductions, setDeductions] = useState(current.annualDeductions ? typedRupees(String(current.annualDeductions)) : "");
  const [from, setFrom] = useState(nextMonth());
  const save = useAction(async () => {
    const result = await api.post<ChangeResult>("/payroll/salaries", {
      employeeCode: person.employeeCode, monthlyBasic: current.monthlyBasic, monthlyHra: current.monthlyHra, monthlyAllowances: current.monthlyAllowances,
      state, regime, annualDeductions: regime === "Old" ? toNumber(deductions) ?? 0 : 0, effectiveFrom: from || null, reason: "Correction",
    });
    await onSaved(); onClose(); after(toast, result, "Tax details changed");
  });
  const f = save.fields;
  return (
    <FormModal title={`${firstName(person.fullName)}’s tax details`} onClose={onClose} action={save} submit="Send for approval" busy="Sending" fields={["state", "regime", "annualDeductions", "effectiveFrom"]}>
      <RadioField label="Tax regime" value={regime} onChange={setRegime} options={[["New", "New"], ["Old", "Old"]]} inline />
      {regime === "Old" && <MoneyField label="Yearly deductions" value={deductions} onChange={setDeductions} error={f.annualDeductions} hint="Section 80C, 80D and others, with proofs checked" />}
      <SelectField label="State for professional tax" value={state} onChange={setState} options={states} error={f.state} />
      <DateField label="Starts on" value={from} onChange={setFrom} error={f.effectiveFrom} hint="Pay stays the same" />
    </FormModal>
  );
}
