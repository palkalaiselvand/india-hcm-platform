"use client";
import { useRouter } from "next/navigation";
import { useState } from "react";
import Link from "next/link";
import { Button, Load, PageHead, State, Table, Tag } from "@/components/ui";
import { Icon } from "@/components/icon";
import { Confirm, useToast } from "@/components/overlays";
import { useSession } from "@/lib/session";
import { api } from "@/lib/api";
import { useData } from "@/lib/hooks";
import { firstName, day, month, plural, rupees, shortRupees, trim, weekday } from "@/lib/format";
import type { Headline, Run } from "@/lib/types";

type Named = { id: string; fullName: string; employeeCode?: string };
type PayrollHome = {
  nextPayday: string; current: Headline; months: { month: string; net: number }[]; past: Run[];
  ready: { companyBankLinked: boolean; rulesCurrent: boolean; rulesVersion: number; people: number; noSalary: Named[]; noBankAccount: Named[]; noPan: Named[] };
};
const SAYS: Record<string, string> = { NotStarted: "Not started yet", Preview: "Review changes", PendingApproval: "Waiting for approval", Approved: "Approved, ready to pay", Paid: "Paid, payslips not shared yet" };

export default function Payroll() {
  const { can } = useSession();
  const router = useRouter();
  const home = useData<PayrollHome>("/payroll/home");
  const [starting, setStarting] = useState(false);
  const prepare = can("payroll.prepare");
  return (
    <>
      <PageHead title="Payroll" lead={home.data && `Your next payday is ${weekday(home.data.nextPayday)} ${day(home.data.nextPayday)}.`} />
      <Load from={home} label="payroll">{(h) => {
        const c = h.current;
        const state = c.openItems ? `Review changes, ${plural(c.openItems, "item")} to fix` : SAYS[c.status] ?? c.status;
        return (
          <>
            <section className="panel night on-night row between g24" style={{ flexDirection: "row" }}><div className="stack g4"><span className="muted">{c.label}</span><strong className="wide" style={{ fontSize: 32, lineHeight: 1.12 }}>{state}</strong>
              <span className="muted">{c.runId ? `${plural(c.people, "person", "people")}, ${rupees(c.net)} net` : `${plural(h.ready.people, "person", "people")} on the team`}</span></div>
              {c.runId ? <Button kind="marigold" size={56} after="next" href={`/payroll/${c.runId}`}>{prepare || c.status === "PendingApproval" ? "Continue" : "Open"}</Button> : prepare && <Button kind="marigold" size={56} after="next" onClick={() => setStarting(true)}>Start {month(c.month, false)}</Button>}</section>
            <div className="row top g40">
              {h.months.length > 0 && <NetPay months={h.months} current={c.month} />}
              <Ready home={h} />
            </div>
            <section className="stack g8"><h2>Past runs</h2>
              {h.past.length ? <Table label="Past runs" rows={h.past} rowKey={(r) => r.id} columns={[
                { head: "Month", width: "24%", cell: (r) => <strong>{r.label}</strong> }, { head: "People", right: true, cell: (r) => r.employeeCount }, { head: "Net pay", right: true, cell: (r) => rupees(r.totalNet) },
                { head: "Approved by", cell: (r) => r.approvedByName }, { head: "Status", cell: status }, { head: "Actions", hideHead: true, right: true, cell: (r) => <Button kind="quiet" size={44} label={`Open ${r.label}`} href={`/payroll/${r.id}`}>Open</Button> },
              ]} phone={(r) => <><span className="stack grow"><strong>{r.label}</strong><span className="small muted num">{plural(r.employeeCount, "person", "people")}, {rupees(r.totalNet)}</span></span><span className="line g8">{status(r)}<Button kind="quiet" size={44} label={`Open ${r.label}`} href={`/payroll/${r.id}`}>Open</Button></span></>} />
                : <State icon="rupee" title="No payrolls yet">Once you’ve paid a month it will show up here.</State>}</section>
            {starting && <Confirm title={`Start ${c.label} payroll?`} yes={`Start ${month(c.month, false)}`} busy="Working out pay" onClose={() => setStarting(false)}
              onYes={async () => { const made = await api.post<{ run: Run }>("/payroll/runs", { month: c.month }); router.push(`/payroll/${made.run.id}`); }}>
              We’ll work out pay for {plural(h.ready.people, "person", "people")} from today’s salaries, attendance and leave. You can still change things until it’s approved.</Confirm>}
          </>
        );
      }}</Load>
    </>
  );
}

const status = (r: Run) => (r.duplicate ? <Tag tone="problem" icon="warning">Extra copy</Tag> : r.status === "Paid" ? <Tag tone="teal">Paid</Tag> : <Tag tone="good">Approved</Tag>);

function NetPay({ months, current }: { months: PayrollHome["months"]; current: string }) {
  const most = Math.max(...months.map((m) => m.net), 1);
  const [size, unit] = most >= 1e7 ? [1e7, "crore"] : most >= 1e5 ? [1e5, "lakh"] : [1e3, "thousand"];
  return (
    <section className="stack g16" style={{ flex: "1 1 340px" }}><h2>Net pay, ₹ {unit}</h2>
      <ul className="plain" style={{ display: "grid", gridTemplateColumns: `repeat(${Math.max(months.length, 4)}, minmax(0, 1fr))`, gap: 10, height: 220 }}>{months.map((m) => (
        <li key={m.month} className="stack g8" style={{ alignItems: "center", justifyContent: "flex-end" }} title={`${month(m.month)}: ${shortRupees(m.net)}`}><strong className="small num">{trim(m.net / size, 2)}</strong><span style={{ width: "100%", maxWidth: 72, height: Math.max(4, (m.net / most) * 150), borderRadius: "10px 10px 4px 4px", background: m.month === current ? "var(--marigold)" : "var(--brand)" }} /><span>{month(m.month, false).slice(0, 3)}</span></li>
      ))}</ul></section>
  );
}

function Ready({ home: { ready: r } }: { home: PayrollHome }) {
  const { can } = useSession();
  const toast = useToast();
  const [reminded, setReminded] = useState(false);
  const remind = async () => {
    try { await Promise.all(r.noPan.map((p) => api.post("/documents/remind", { employeeCode: p.employeeCode, about: "PAN" }))); setReminded(true); toast.done(`Reminded ${plural(r.noPan.length, "person", "people")}`); }
    catch (e) { toast.failed((e as Error).message); }
  };
  const who = (people: Named[], one: string, many: string) => (people.length === 1 ? `${people[0].fullName} ${one}` : `${people.length} people ${many}`);
  const fix = (people: Named[], what: string) => (people.length === 1 ? <Link href={`/people/${people[0].id}?tab=pay`} aria-label={`Fix ${firstName(people[0].fullName)}’s ${what}`}>Fix</Link> : <Link href="/people" aria-label={`Fix ${what}`}>Fix</Link>);
  const line = (ok: boolean, text: string, action?: React.ReactNode) => <li key={text} style={{ flexWrap: "nowrap" }}><span className={ok ? "good-text line" : "line"} style={ok ? undefined : { color: "var(--on-check)" }}><Icon name={ok ? "check" : "warning"} size={22} /></span><span className="grow">{text}</span>{!ok && action}</li>;
  return (
    <section className="stack g16" style={{ flex: "1 1 340px" }}><h2>Ready for payday?</h2><ul className="lines tight">
      {line(r.companyBankLinked, r.companyBankLinked ? "Company bank account is linked" : "No company bank account to pay from", can("tenant.admin") ? <Link href="/settings/company">Add it</Link> : <span className="small muted">Ask your workspace owner</span>)}
      {line(r.rulesCurrent, r.rulesCurrent ? "Tax rules are up to date" : "Tax rules are for an earlier year", <Link href="/tax-rules">Check</Link>)}
      {line(!r.noSalary.length, r.noSalary.length ? who(r.noSalary, "has no salary", "have no salary") : "Everyone has a salary", fix(r.noSalary, "salary"))}
      {line(!r.noBankAccount.length, r.noBankAccount.length ? who(r.noBankAccount, "has no bank account", "have no bank account") : "Everyone has a bank account", fix(r.noBankAccount, "bank account"))}
      {line(!r.noPan.length, r.noPan.length ? who(r.noPan, "hasn’t shared their PAN", "haven’t shared their PAN") : "Everyone has shared their PAN", reminded ? <span className="small muted">Reminded</span> : can("employee.write") ? <button type="button" className="link" onClick={() => void remind()}>Remind {r.noPan.length === 1 ? "them" : "all"}</button> : undefined)}
    </ul></section>
  );
}
