"use client";
import { useParams, useRouter } from "next/navigation";
import { useState } from "react";
import { Banner, Button, Load, PageHead, State, Table, Tag } from "@/components/ui";
import { Avatar } from "@/components/ui";
import { Icon } from "@/components/icon";
import { SelectField, TextField } from "@/components/fields";
import { Confirm, Drawer, FormModal, Menu, useToast } from "@/components/overlays";
import { deducted, earned, takenOut } from "@/components/pay/payslip";
import { RunFiles } from "@/components/pay/run-files";
import { useSession } from "@/lib/session";
import { useFrame } from "@/components/shell";
import { api } from "@/lib/api";
import { useAction, useData } from "@/lib/hooks";
import { day, month, plain, plural, rupees, signed, trim, weekday } from "@/lib/format";
import type { Payslip, RunDetail } from "@/lib/types";

const STEPS = ["Lock attendance", "Review changes", "Second approval", "Pay salaries", "Share payslips"];
const COSTS: Record<string, string> = { TDS: "Income tax (TDS)", PF: "Provident fund", ESI: "ESI", PT: "Professional tax" };
type Ask = "approve" | "paid" | "share" | "discard" | "sendBack" | "send";

export default function PayrollRun() {
  const { id } = useParams<{ id: string }>();
  const { can } = useSession();
  const { recount } = useFrame();
  const router = useRouter();
  const toast = useToast();
  const detail = useData<RunDetail>(`/payroll/runs/${id}`);
  const [ask, setAsk] = useState<Ask>();
  const prepare = can("payroll.prepare");
  const back: [string, string] = ["/payroll", "All payroll runs"];
  if (!detail.data) return <><PageHead title="Payroll" back={back} /><Load from={detail} label="this payroll" rows={6}>{() => null}</Load></>;
  const d = detail.data;
  const { run } = d;
  const name = month(run.month, false);
  const people = plural(run.employeeCount, "person", "people");
  const act = async (what: string, done: string, body?: unknown) => { await api.post(`/payroll/runs/${id}/${what}`, body); await detail.reload(); recount(); toast.done(done); };
  const close = () => setAsk(undefined);

  let main: React.ReactNode = null, hint = "";
  if (run.status === "Preview" && prepare) {
    main = <Button size={56} disabled={d.openItems > 0} describedBy="run-hint" onClick={() => setAsk("send")}>Send for approval</Button>;
    hint = d.openItems ? `Fix ${plural(d.openItems, "item")} first` : d.approver ? `${d.approver} will approve it` : "Nobody else can approve payroll yet";
  } else if (run.status === "PendingApproval" && d.canApprove) {
    main = <div className="row g10"><Button kind="second" size={56} onClick={() => setAsk("sendBack")}>Send back</Button><Button size={56} onClick={() => setAsk("approve")}>Approve payroll</Button></div>;
    hint = `Prepared by ${run.preparedByName}`;
  } else if (run.status === "PendingApproval" && prepare) {
    main = <Button kind="second" onClick={() => setAsk("sendBack")}>Take it back</Button>; hint = `Waiting for ${d.approver ?? "an approver"}`;
  } else if (run.status === "Approved" && prepare) { main = <Button size={56} onClick={() => setAsk("paid")}>Mark as paid</Button>; hint = "After the bank confirms the transfer"; }
  else if (run.status === "Paid" && !run.sharedAt && prepare) { main = <Button size={56} onClick={() => setAsk("share")}>Share payslips</Button>; hint = `${people} will be told`; }

  const now = Math.min(d.step, 6);
  const says = [
    run.createdAt ? `Done on ${day(run.createdAt)}` : "", now > 2 ? `Done by ${run.preparedByName}` : "You are here",
    now > 3 ? `Approved by ${run.approvedByName}` : now === 3 ? `Waiting for ${d.approver ?? "an approver"}` : d.approver ?? "Needs a second person", now > 4 ? `Done on ${day(run.paidAt!)}` : `${weekday(d.payday)} ${day(d.payday)}`, now > 5 ? `Done on ${day(run.sharedAt!)}` : `${weekday(d.payday)} ${day(d.payday)}`,
  ];
  return (
    <>
      <PageHead title={`${run.label} payroll`} lead={`${people}, paid on ${weekday(d.payday)} ${day(d.payday)}`} back={back}>
        <div className="row g10" style={{ alignItems: "flex-start" }}><div className="stack g6" style={{ alignItems: "flex-end" }}>{main}{hint && <span id="run-hint" className="small muted" aria-live="polite">{hint}</span>}</div>
          {run.status === "Preview" && prepare && <Menu label="More actions" items={[{ label: "Work out pay again", icon: "working", onClick: () => { api.post("/payroll/runs", { month: run.month }).then(async () => { await detail.reload(); toast.saved("Worked out again"); }, (e: Error) => toast.failed(e.message)); } }, { label: "Discard this payroll", icon: "bin", risky: true, onClick: () => setAsk("discard") }]} />}</div>
      </PageHead>
      {run.duplicate && <Banner tone="problem" title={`This is an extra copy of ${run.label}`}>{run.label} was run more than once before this was prevented. This copy isn’t counted in returns, payslips or totals.</Banner>}
      {run.sentBackNote && run.status === "Preview" && <Banner tone="check" title="Sent back for changes">“{run.sentBackNote}”</Banner>}
      <ol className="run-steps" aria-label="Payroll steps">{STEPS.map((s, i) => <li key={s} aria-current={i + 1 === now ? "step" : undefined} className="stack g8"><span className={`piece${i + 1 < now ? " done" : i + 1 === now ? " now" : ""}`} /><span className="stack"><strong>{i + 1}. {s}</strong><span className="small muted">{says[i]}</span></span></li>)}</ol>
      <div className="row top g24">
        <Moved d={d} />
        {run.status === "Preview" ? <Fix d={d} canFix={prepare} onDecide={async (key, action) => { await api.post(`/payroll/runs/${id}/decisions`, { key, action }); await detail.reload(); }} />
          : <Next d={d} prepare={prepare} />}
      </div>
      <People d={d} />
      <section className="stack g16"><h2>What the company pays, and when</h2>
        <dl className="grid" style={{ gridTemplateColumns: "repeat(auto-fit, minmax(min(190px, 100%), 1fr))", gap: 12 }}>{[{ kind: "Employees", amount: run.totalNet, due: d.payday, detail: "" }, ...d.costs].map((c) => <div key={c.kind + c.detail} className="panel" style={{ gap: 2, padding: 20 }}><dt>{COSTS[c.kind] ?? c.kind}{c.detail && `, ${c.detail}`}</dt><dd className="num strong" style={{ fontSize: 22 }}>{rupees(c.amount)}</dd><dd className="small muted">Due {day(c.due)}</dd></div>)}</dl></section>

      {ask === "send" && <Confirm title={`Send ${name} payroll for approval?`} yes="Send for approval" busy="Checking the figures" onClose={close} onYes={() => act("submit", `Sent to ${d.approver}`)}><p>{rupees(run.totalNet)} for {people}. {d.approver ? `${d.approver} will be told.` : ""} Nothing is paid yet.</p>{d.held > 0 && <p>{plural(d.held, "payment")} worth {rupees(d.heldNet)} {d.held === 1 ? "is" : "are"} on hold.</p>}</Confirm>}
      {ask === "approve" && <Confirm title={`Approve ${name} payroll?`} yes={`Approve ${rupees(run.totalNet)}`} busy="Approving" onClose={close} onYes={() => act("approve", `${name} payroll approved`)}>{people} will be paid on {weekday(d.payday)} {day(d.payday)}. The figures can’t be changed after this.</Confirm>}
      {ask === "paid" && <Confirm title={`Mark ${name} as paid?`} yes="Mark as paid" busy="Saving" onClose={close} onYes={() => act("paid", `${name} marked as paid`)}>Do this once the bank has sent {rupees(run.totalNet - d.heldNet)} to {plural(run.employeeCount - d.held, "person", "people")}. It can’t be undone.</Confirm>}
      {ask === "share" && <Confirm title={`Share ${name} payslips?`} yes={`Share with ${people}`} busy="Sharing" onClose={close} onYes={() => act("share", "Payslips shared")}>Everyone gets a notification and can open their payslip.</Confirm>}
      {ask === "discard" && <Confirm title={`Discard ${name} payroll?`} risky no="Keep it" yes="Discard payroll" busy="Discarding" onClose={close} onYes={async () => { await api.remove(`/payroll/runs/${id}`); toast.done(`${name} payroll discarded`); router.push("/payroll"); }}>Your choices for {people} go too. Salaries, leave and attendance stay. You can start {name} again.</Confirm>}
      {ask === "sendBack" && <SendBack name={run.preparedByName} mine={!d.canApprove} onClose={close} onSend={(note) => act("send-back", d.canApprove ? `Sent back to ${run.preparedByName}` : "Taken back", { note })} />}
    </>
  );
}

function SendBack({ name, mine, onSend, onClose }: { name: string; mine: boolean; onSend: (note: string) => Promise<void>; onClose: () => void }) {
  const [note, setNote] = useState("");
  const send = useAction(async () => { await onSend(note); onClose(); });
  return <FormModal title={mine ? "Take this payroll back?" : "Send this payroll back?"} onClose={onClose} action={send} submit={mine ? "Take it back" : "Send back"} busy="Sending" fields={["note"]}><TextField label={mine ? "Why? (optional)" : "What should change?"} value={note} onChange={setNote} error={send.fields.note} hint={mine ? "The approver sees this" : `${name} sees this`} maxLength={300} autoFocus /></FormModal>;
}

/** From last month's total to this one, one cause at a time. */
function Moved({ d }: { d: RunDetail }) {
  const { run, previous } = d;
  if (!previous) return <section className="panel" style={{ flex: "3 1 480px" }}><div><h2>Net pay is {rupees(run.totalNet)}</h2><p className="muted">For {plural(run.employeeCount, "person", "people")}. Next month you’ll see what moved it.</p></div></section>;
  const diff = run.totalNet - previous.net;
  const parts = d.movements.filter((m) => m.amount !== 0);
  const upTo = (n: number) => parts.slice(0, n).reduce((sum, m) => sum + m.amount, previous.net);
  const bars = parts.map((m, i) => ({ ...m, from: upTo(i), to: upTo(i + 1) }));
  const all = [previous.net, run.totalNet, ...bars.map((b) => b.to)];
  const low = Math.min(...all), span = Math.max(...all) - low || 1;
  const at = (v: number) => 1 + ((v - low) / span) * 96;
  const end = (label: string, amount: number) => <div className="bridge"><strong>{label}</strong><span><span style={{ left: `${at(amount)}%`, width: 6, height: 26, borderRadius: 99, background: "var(--text)" }} /></span><strong className="num">{rupees(amount)}</strong></div>;
  return (
    <section className="panel" style={{ flex: "3 1 480px" }}><div><h2>{diff === 0 ? "Net pay is the same" : `Net pay is ${diff > 0 ? "up" : "down"} ${rupees(Math.abs(diff))}`}</h2><p className="muted">What moved it from {month(previous.month, false)} to {month(run.month, false)}</p></div>
      <div>{end(month(previous.month, false), previous.net)}
        {bars.map((b) => <div key={b.label} className="bridge"><span>{b.label}</span><span aria-hidden="true"><span style={{ left: `${at(Math.min(b.from, b.to))}%`, width: `${Math.max(1, (Math.abs(b.amount) / span) * 96)}%`, top: 2, height: 22, borderRadius: 6, background: b.amount > 0 ? "var(--brand)" : "var(--marigold)" }} /></span><span className="num">{signed(b.amount)}</span></div>)}
        {end(month(run.month, false), run.totalNet)}</div></section>
  );
}

function Fix({ d, canFix, onDecide }: { d: RunDetail; canFix: boolean; onDecide: (key: string, action: string | null) => Promise<void> }) {
  const toast = useToast();
  const [busy, setBusy] = useState("");
  const decide = async (key: string, action: string | null) => { setBusy(key + action); try { await onDecide(key, action); } catch (e) { toast.failed((e as Error).message); } finally { setBusy(""); } };
  if (!d.issues.length) return <section className="panel good" style={{ flex: "2 1 340px" }}><h2>Nothing to fix</h2><p>Everyone has a salary and a bank account.</p></section>;
  return (
    <section className={d.openItems ? "panel check" : "panel good"} style={{ flex: "2 1 340px" }}><h2 aria-live="polite">{d.openItems ? `${plural(d.openItems, "item")} to fix` : "All fixed"}</h2>
      <ul className="plain stack">{d.issues.map((i) => {
        const done = i.options.find((o) => o.action === i.decision);
        return <li key={i.key} className="stack g12" style={{ padding: "16px 0", borderTop: "1px solid color-mix(in srgb, currentColor 18%, transparent)" }}><div><strong>{i.title}</strong><p>{i.detail}</p></div>
          {done ? <div className="row between g8"><span className="line g8 strong" style={{ color: "var(--link)" }}><Icon name="check" />{done.outcome}</span>{canFix && <Button kind="quiet" size={44} busy={busy === `${i.key}null`} label={`Change: ${i.title}`} onClick={() => void decide(i.key, null)}>Change</Button>}</div>
            : canFix && <div className="row g8">{i.options.map((o) => <Button key={o.action} kind="second" size={44} busy={busy === i.key + o.action} onClick={() => void decide(i.key, o.action)}>{o.label}</Button>)}</div>}</li>;
      })}</ul></section>
  );
}

function Next({ d, prepare }: { d: RunDetail; prepare: boolean }) {
  const { run } = d;
  const text = run.status === "PendingApproval" ? [`Waiting for ${d.approver ?? "an approver"}`, d.canApprove ? "Check the figures, then approve or send it back." : `Sent on ${run.submittedAt ? day(run.submittedAt) : ""}. Nothing is paid yet.`]
    : run.status === "Approved" ? ["Approved, ready to pay", "Download the bank file and upload it in your bank’s website."] : run.sharedAt ? ["All done", `Paid on ${day(run.paidAt!)}. Everyone has their payslip.`] : ["Paid", "Share the payslips so people can see theirs."];
  return (
    <section className={`panel ${run.status === "PendingApproval" ? "info" : "teal"}`} style={{ flex: "2 1 340px" }}><div><h2>{text[0]}</h2><p>{text[1]}</p></div>
      {d.held > 0 && <p className="line top g8"><Icon name="lock" /><span>{plural(d.held, "payment")} worth {rupees(d.heldNet)} {d.held === 1 ? "is" : "are"} on hold.</span></p>}
      {run.status !== "PendingApproval" && <RunFiles run={run} held={d.held} prepare={prepare} />}</section>
  );
}

/** Whose pay changed since last month, and why. Filter shows everyone. */
function People({ d }: { d: RunDetail }) {
  const { run, previous } = d;
  const toast = useToast();
  const [filtering, setFiltering] = useState(false);
  const [show, setShow] = useState<"changed" | "all">("changed");
  const [department, setDepartment] = useState("");
  const [more, setMore] = useState(false);
  const [open, setOpen] = useState<Payslip>();
  const all = useData<Payslip[]>(show === "all" ? `/payroll/runs/${run.id}/payslips` : null);
  const last = previous ? month(previous.month, false) : "";
  type Row = { slip: Payslip; note?: string; detail?: string };
  const since = (c: RunDetail["changes"][number]) => (c.previousNet === null ? "First pay" : c.change > 0 ? `+${plain(c.change)}` : plain(c.change));
  const rows: Row[] = show === "changed" ? d.changes.map((c) => ({ slip: c.slip, note: since(c), detail: c.reason })) : (all.data ?? []).map((slip) => { const c = d.changes.find((x) => x.slip.id === slip.id); return { slip, note: c ? since(c) : previous ? "Same" : "", detail: c?.reason }; });
  const departments = [...new Set(rows.map((r) => r.slip.department).filter(Boolean))].sort();
  const matching = rows.filter((r) => !department || r.slip.department === department);
  const shown = more ? matching : matching.slice(0, 8);
  const save = useAction(async () => { try { await api.download(`/reports/payroll/${run.id}.csv`, `salary-register-${run.month}.csv`); toast.saved("Salary register downloaded"); } catch (e) { toast.failed((e as Error).message); } });
  const days = (p: Payslip) => `${trim(p.paidDays, 1)} of ${p.daysInMonth}`;
  const person = (p: Payslip) => <div className="line g12"><Avatar name={p.employeeName} size={40} /><span className="stack"><button type="button" className="name name-button" onClick={() => setOpen(p)}>{p.employeeName}</button><span className="small muted">{[p.employeeCode, p.designation].filter(Boolean).join(", ")}</span>{p.onHold && <span><Tag tone="check" icon="lock">On hold</Tag></span>}</span></div>;
  return (
    <section className="stack g8">
      <div className="row between g12"><h2>{show === "all" ? plural(matching.length, "person", "people") : previous ? `${plural(d.changes.length, "person’s", "people’s")} pay changed` : plural(d.changes.length, "first payslip")}</h2>
        <div className="row g10"><Button kind="second" size={44} icon="filter" onClick={() => setFiltering(!filtering)}>Filter</Button><Button kind="second" size={44} icon="download" busy={save.busy} onClick={() => void save.run()}>Export</Button></div></div>
      {filtering && <div className="panel grid cols-3" style={{ padding: 16 }}><SelectField label="Show" value={show} onChange={(v) => setShow(v as "changed" | "all")} options={[["changed", last ? `Changed since ${last}` : "New this month"], ["all", "Everyone"]]} /><SelectField label="Department" value={department} onChange={setDepartment} placeholder="Any" options={departments} /></div>}
      {!matching.length ? (show === "all" && !all.data ? <Load from={all} label="everyone">{() => null}</Load> : <State icon="check" tone="good" title={department ? "Nobody in this department" : "Nobody’s pay changed"}>{department ? "Try another department." : `Everyone gets the same as in ${last}.`}</State>) : (
        <Table label="Pay by person" rows={shown} rowKey={(r) => r.slip.id} columns={[
          { head: "Employee", width: "27%", cell: (r) => person(r.slip) }, { head: "Days paid", right: true, cell: (r) => days(r.slip) }, { head: "Gross", right: true, cell: (r) => plain(r.slip.gross) }, { head: "PF", right: true, cell: (r) => plain(r.slip.pf) },
          { head: "Prof. tax", right: true, cell: (r) => plain(r.slip.professionalTax) }, { head: "TDS", right: true, cell: (r) => plain(r.slip.tds) }, { head: "Net pay", right: true, cell: (r) => <strong>{plain(r.slip.net)}</strong> },
          { head: last ? `Since ${last}` : "Note", right: true, width: "18%", cell: (r) => <>{r.note}{r.detail && r.detail !== r.note && <div className="small muted">{r.detail}</div>}</> },
        ]} phone={(r) => <>{person(r.slip)}<span className="stack" style={{ textAlign: "right" }}><strong className="num">{rupees(r.slip.net)}</strong><span className="small muted num">{r.note}</span>{r.detail && r.detail !== r.note && <span className="small muted">{r.detail}</span>}</span></>} />
      )}
      {matching.length > 8 && <div><Button kind="soft" size={44} onClick={() => setMore(!more)}>{more ? "Show fewer" : `Show the other ${matching.length - 8}`}</Button></div>}
      {open && <Drawer title={open.employeeName} onClose={() => setOpen(undefined)}>
        <div><span className="muted">{run.label}, {days(open)} days</span><div className="big">{rupees(open.net)}</div></div>
        {open.onHold && <Banner tone="check" icon="lock" title="On hold">{open.holdReason}</Banner>}
        <dl className="pairs">{earned(open).map(([name, amount]) => <div key={name}><dt>{name}</dt><dd>{rupees(amount)}</dd></div>)}{deducted(open).map(([name, amount]) => <div key={name}><dt>{name}</dt><dd>{amount ? rupees(-amount) : "₹0"}</dd></div>)}<div className="total"><dt>Net pay</dt><dd>{rupees(open.gross + open.reimbursements - takenOut(open))}</dd></div></dl>
        <dl className="pairs">{([["Full month", rupees(open.fullMonthGross)], ["Bank account", open.accountEnding ? `${open.bankName}, ending ${open.accountEnding}` : "Not added"], ["Tax regime", open.regime], ["State", open.state], ["Employer PF", rupees(open.employerPf)], ...(open.employerEsi ? [["Employer ESI", rupees(open.employerEsi)]] : [])] as [string, string][]).map(([name, value]) => <div key={name}><dt className="muted">{name}</dt><dd>{value}</dd></div>)}</dl>
      </Drawer>}
    </section>
  );
}
