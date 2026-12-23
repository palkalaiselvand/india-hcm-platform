"use client";
import Link from "next/link";
import { useRouter } from "next/navigation";
import { Avatar, Button, Chip, Load, PageHead, State, StatusTag, type Tone } from "@/components/ui";
import { Icon, type IconName } from "@/components/icon";
import { AlertButton } from "@/components/shell";
import { ClockPanel, type Punch } from "@/components/time/clock";
import { useSession } from "@/lib/session";
import { useData } from "@/lib/hooks";
import { day, dayRange, daysBetween, firstName, inDays, inWords, list, month, plural, rupees, shortDay, shortRupees, weekday } from "@/lib/format";
import type { Balance, Claim, Headline, Leave } from "@/lib/types";

type Home = {
  today: string; payday: string; approvals: number; nextApproval: { name: string; title: string; urgent: boolean; employeeCode: string | null } | null;
  payroll: Headline | null; filing: { title: string; due: string; status: string } | null; joiners: { name: string; joiningDate: string }[];
  away: { name: string; back: string }[]; comingUp: { date: string; text: string }[];
};
type Todo = { icon: IconName; title: string; detail: string; action: string; href: string };

const NEXT: Record<string, [string, string]> = {
  NotStarted: ["Start", "Lock attendance and see what changed."], Preview: ["Review", "It can go for approval once you’ve checked the changes."],
  PendingApproval: ["Approve", "Someone else prepared it. Check it and approve."], Approved: ["Pay", "It’s approved. Download the bank file and pay everyone."], Paid: ["Share payslips for", "Salaries are paid. Share the payslips."],
};

function todos(h: Home, can: (...p: string[]) => boolean): Todo[] {
  const items: Todo[] = [];
  const p = h.payroll;
  if (p && p.openItems > 0) items.push({ icon: "rupee", title: `Fix ${plural(p.openItems, "payroll item")}`, detail: `${month(p.month, false)} pay can go for approval once ${p.openItems === 1 ? "this is" : "these are"} done.`, action: "Review payroll", href: p.runId ? `/payroll/${p.runId}` : "/payroll" });
  else if (p && p.status !== "Shared" && NEXT[p.status]) {
    const mine = p.status === "PendingApproval" ? can("payroll.approve") : can("payroll.prepare", "payroll.approve");
    if (mine && !(p.status === "PendingApproval" && p.approver === null)) items.push({ icon: "rupee", title: `${NEXT[p.status][0]} ${month(p.month, false)} payroll`, detail: NEXT[p.status][1], action: "Open payroll", href: p.runId ? `/payroll/${p.runId}` : "/payroll" });
  }
  if (h.approvals > 0) {
    const n = h.nextApproval;
    items.push({ icon: "calendar", title: `Decide ${plural(h.approvals, "request")}`, detail: n ? (n.urgent && n.employeeCode ? `${firstName(n.name)} needs an answer today. ${n.title}.` : `Next: ${n.name}, ${n.title.charAt(0).toLowerCase()}${n.title.slice(1)}.`) : "", action: "Open requests", href: "/approvals" });
  }
  if (h.joiners.length && can("employee.write")) items.push({ icon: "joiner", title: `Welcome ${plural(h.joiners.length, "new joiner")}`, detail: h.joiners.length > 3 ? `The first starts on ${day(h.joiners[0].joiningDate)}.` : `${list(h.joiners.map((j) => j.name))} ${h.joiners.length === 1 ? "starts" : "start"} on ${list([...new Set(h.joiners.map((j) => day(j.joiningDate)))])}.`, action: "Check progress", href: "/onboarding" });
  if (h.filing) items.push({ icon: "shield", title: h.filing.title, detail: h.filing.status === "Overdue" ? `This was due on ${day(h.filing.due)}. Late filing can cost interest.` : `Due on ${day(h.filing.due)}.`, action: "Open compliance", href: "/compliance" });
  return items;
}

export default function HomePage() {
  const { me, can } = useSession();
  const home = useData<Home>("/home");
  const runsThings = can("employee.read");
  const h = home.data;
  const items = h ? todos(h, can) : [];
  const date = h && `${weekday(h.today)} ${day(h.today)}`;
  const router = useRouter();
  const title = !runsThings || !h ? `Hi ${firstName(me.fullName)}` : items.length === 0 ? "You’re all caught up" : `${inWords(items.length)} ${items.length === 1 ? "thing needs" : "things need"} you today`;
  return (
    <>
      <div className="phone-only-flex line between g12"><div className="stack"><h1 style={{ fontSize: 30 }}>Hi {firstName(me.fullName)}</h1><span className="muted">{date ?? "\u00a0"}</span></div><AlertButton onClick={() => router.push("/alerts")} unread={me.unread} /></div>
      <div className="wide-only"><PageHead title={title} lead={h && `${date}. ${h.payroll ? `Payday is ${inDays(h.payday, h.today).toLowerCase()}.` : `Next payday is ${day(h.payday)}.`}`} /></div>
      {me.employeeCode && <MyDay payday={h?.payday} today={h?.today} runsThings={runsThings} />}
      <Load from={home} label="your day">{(data) => <>{runsThings && <Work home={data} items={items} />}<ComingUp items={data.comingUp} /></>}</Load>
    </>
  );
}

/** What everyone sees on a phone, and what employees see everywhere: the clock, payday, leave and their requests. */
function MyDay({ payday, today, runsThings }: { payday?: string; today?: string; runsThings: boolean }) {
  const punches = useData<Punch[]>("/me/attendance");
  const balances = useData<Balance[]>("/me/leave/balance");
  const leave = useData<Leave[]>("/me/leave");
  const claims = useData<{ items: Claim[] }>("/me/expenses");
  const left = balances.data?.filter((b) => b.quota > 0).reduce((sum, b) => sum + b.balance, 0);
  const recent = [
    ...(leave.data ?? []).filter((l) => l.status === "Pending" || (today && l.to >= today && l.status !== "Cancelled")).map((l) => ({ id: l.id, icon: "calendar" as const, title: `${l.leaveType} leave`, detail: dayRange(l.from, l.to), status: l.status })),
    ...(claims.data?.items ?? []).filter((c) => c.status === "Pending" || (today && daysBetween(c.expenseDate, today) < 31 && c.status !== "Cancelled")).map((c) => ({ id: c.id, icon: "receipt" as const, title: c.description || c.category, detail: rupees(c.amount), status: c.status })),
  ].slice(0, 4);
  return (
    <div className={runsThings ? "phone-only-flex stack g24" : "stack g24"}>
      <ClockPanel punches={punches} phone />
      <section className="grid" style={{ gridTemplateColumns: "repeat(2, minmax(0, 1fr))", gap: 12 }}>
        <Link href="/my-pay" className="panel check tile"><span>Next payday</span><strong className="h3 wide">{payday ? shortDay(payday) : "\u00a0"}</strong><span className="small">{payday && inDays(payday, today)}</span></Link>
        <Link href="/time" className="panel info tile"><span>Leave left</span><strong className="h3 wide">{left === undefined ? "\u00a0" : plural(left, "day")}</strong><span className="small">Casual, sick, earned</span></Link>
      </section>
      <section className="stack g12"><h2 className="h3">Your requests</h2>
        {recent.length ? recent.map((r) => <div key={r.id} className="line g12" style={{ padding: 16, borderRadius: 16, background: "var(--mist)" }}><span style={{ color: "var(--link)" }}><Icon name={r.icon} size={24} /></span><span className="stack grow"><strong>{r.title}</strong><span className="small muted num">{r.detail}</span></span><StatusTag status={r.status} /></div>)
          : <p className="muted">Nothing is waiting. Leave and claims you send will show up here.</p>}</section>
    </div>
  );
}

function Work({ home: h, items }: { home: Home; items: Todo[] }) {
  const p = h.payroll;
  return (
    <div className="row top g40">
      <section aria-label="To do" className="wide-col">
        {items.length ? <ul className="lines todo">{items.map((t, i) => <li key={t.title}><Chip icon={t.icon} /><div className="stack grow-260"><strong className="item">{t.title}</strong><span className="muted">{t.detail}</span></div><Button kind={i === 0 ? "main" : "second"} size={44} href={t.href}>{t.action}</Button></li>)}</ul>
          : <State icon="check" tone="good" title="All caught up">New requests and payroll steps will show up here.</State>}
      </section>
      <aside className="side-col stack g20">
        {p && <section className="panel night on-night"><h2 className="h3">{month(p.month, false)} payroll</h2>
          <div className="line between g12" style={{ alignItems: "flex-end" }}><strong className="big">{p.net > 0 ? shortRupees(p.net) : "Not started"}</strong>{p.people > 0 && <span>{plural(p.people, "person", "people")}</span>}</div>
          <div style={{ display: "grid", gridTemplateColumns: "repeat(5, minmax(0, 1fr))", gap: 4 }} role="img" aria-label={`Step ${p.step} of 5`}>{[1, 2, 3, 4, 5].map((n) => <span key={n} className={`piece${n < p.step || p.status === "Shared" ? " done" : ""}`} style={n === p.step && p.status !== "Shared" ? { background: "linear-gradient(90deg, var(--marigold) 50%, var(--night-track) 50%)" } : undefined} />)}</div>
          <p style={{ color: "var(--night-text)" }}>{p.status === "Shared" ? "Done. Payslips are on everyone’s phone." : `Step ${p.step} of 5.${p.approver && p.step <= 3 ? ` ${p.step === 3 ? "Now" : "Next"}, ${p.approver} approves it.` : ""}`}</p></section>}
        <section className="panel"><h2 className="h3">Away today</h2>
          {h.away.length ? <ul className="plain stack g12">{h.away.map((a) => <li key={a.name} className="line g10"><Avatar name={a.name} size={36} /><span className="semi grow">{a.name}</span><span className="small muted">Back {weekday(a.back)}</span></li>)}</ul> : <p className="muted">Everyone is in.</p>}</section>
      </aside>
    </div>
  );
}

const LOOKS: [RegExp, Tone, IconName][] = [[/closed|holiday/i, "check", "calendar"], [/turns? \d|year/i, "pink", "gift"], [/payday/i, "teal", "rupee"], [/start/i, "info", "joiner"]];
function ComingUp({ items }: { items: Home["comingUp"] }) {
  if (!items.length) return null;
  return (
    <section className="stack g16"><div className="row between g12"><h2>Coming up</h2><Button kind="quiet" size={44} after="next" href="/calendar">Open calendar</Button></div>
      <ul className="plain grid cols-3">{items.slice(0, 4).map((c) => { const [, tone, icon] = LOOKS.find(([r]) => r.test(c.text)) ?? [null, "violet" as Tone, "calendar" as IconName]; return <li key={c.date + c.text} className={`panel ${tone}`} style={{ gap: 10, padding: 20 }}><span className="line between"><strong className="h3 wide">{shortDay(c.date)}</strong><Icon name={icon} size={22} /></span><span>{c.text}</span></li>; })}</ul></section>
  );
}
