"use client";
import { useState } from "react";
import { Banner, Button, IconButton, Load, PageHead, State, StatusTag, Table } from "@/components/ui";
import { DateField, TextField } from "@/components/fields";
import { Confirm, FormModal, useToast } from "@/components/overlays";
import { ClockPanel, worked, type Punch } from "@/components/time/clock";
import { LeaveForm } from "@/components/time/leave-form";
import { useSession } from "@/lib/session";
import { api, query } from "@/lib/api";
import { useAction, useData, wrong } from "@/lib/hooks";
import { byDate, isWeekend, monday } from "@/lib/calendar";
import { addDays, dayRange, plural, shortDay, todayInIndia, weekday } from "@/lib/format";
import type { Balance, Holiday, Leave } from "@/lib/types";

type Fix = { id: string; date: string; status: string; reason: string; checkIn: string | null; checkOut: string | null };
const BARS: Record<string, string> = { Casual: "var(--marigold)", Sick: "var(--brand)", Earned: "#3e7cb8" };

export default function Time() {
  const { me, can } = useSession();
  if (!me.employeeCode) {
    return <><PageHead title="Time and leave" /><State icon="calendar" tone="info" title="Your sign-in isn’t linked to an employee record" action={can("leave.approve") && <Button kind="second" size={44} href="/approvals">Open approvals</Button>}>Hours and leave belong to a person’s record. Ask HR to link yours.</State></>;
  }
  return <Mine />;
}

function Mine() {
  const { me, can } = useSession();
  const today = todayInIndia();
  const start = monday(today);
  const punches = useData<Punch[]>(`/me/attendance${query({ from: start, to: addDays(start, 6) })}`);
  const balances = useData<Balance[]>("/me/leave/balance");
  const requests = useData<Leave[]>("/me/leave");
  const fixes = useData<Fix[]>("/me/attendance/corrections");
  const holidays = useData<Holiday[]>("/me/holidays");
  const profile = useData<{ managerName: string | null }>("/me/profile");
  const [open, setOpen] = useState<"leave" | "fix">();
  const [sent, setSent] = useState(false);
  const [cancelling, setCancelling] = useState<Leave>();
  const approver = profile.data?.managerName ?? null;
  const named = byDate(holidays.data);
  const onLeave = (date: string) => requests.data?.some((r) => r.status === "Approved" && r.from <= date && r.to >= date);
  const apply = <><span className="wide-only"><Button icon="plus" onClick={() => { setOpen("leave"); setSent(false); }}>Apply for leave</Button></span><span className="phone-only full"><Button icon="plus" size={56} full href="/time/apply">Apply for leave</Button></span></>;

  return (
    <>
      <PageHead title="Time and leave" lead={can("leave.approve") ? "Your own hours and leave. Team requests are in Approvals." : "Your hours and leave."}>{apply}</PageHead>
      <ClockPanel punches={punches} />
      <section className="stack g16">
        <div className="row between g12"><h2>This week</h2><Button kind="quiet" size={44} after="next" onClick={() => setOpen("fix")}>Fix a missed punch</Button></div>
        <ul className="week">{Array.from({ length: 7 }, (_, i) => {
          const date = addDays(start, i);
          const punch = punches.data?.find((p) => p.date === date);
          const now = date === today;
          const says = named[date] ? "Holiday" : onLeave(date) ? "On leave" : punch?.checkIn ? (punch.checkOut ? worked(punch) : now ? "On the clock" : "No clock-out") : isWeekend(date, me.weekend) ? "Off" : date < today ? "Nothing" : "";
          return <li key={date} className={now ? "now" : named[date] ? "holiday" : undefined} aria-current={now ? "date" : undefined}><span className="small">{weekday(date).slice(0, 3)}</span><strong className="num" style={{ fontSize: 24 }}>{Number(date.slice(8))}</strong><span className="small semi">{says || "\u00a0"}</span></li>;
        })}</ul>
        {fixes.data?.filter((x) => x.status === "Pending").map((x) => <Banner key={x.id} tone="check" title={`Your fix for ${shortDay(x.date)} is waiting`}>{approver ?? "HR"} decides it.</Banner>)}
      </section>
      <section className="stack g16"><h2>Leave balance</h2>
        <Load from={balances} label="your balance">{(rows) => (
          <ul className="plain grid" style={{ gridTemplateColumns: "repeat(auto-fit, minmax(min(240px, 100%), 1fr))" }}>{rows.filter((b) => b.quota > 0).map((b) => (
            <li key={b.leaveType} className="panel" style={{ gap: 12, padding: 20 }}><span className="semi">{b.leaveType}</span><span style={{ display: "flex", alignItems: "baseline", gap: 6 }}><strong className="big">{b.balance}</strong><span className="muted">of {plural(b.quota, "day")} left{b.waiting > 0 && `, ${b.waiting} waiting`}</span></span>
              <div className="bar"><span style={{ width: `${(b.balance / b.quota) * 100}%`, background: BARS[b.leaveType] }} /></div></li>
          ))}</ul>
        )}</Load></section>
      {open === "leave" && balances.data && (
        <section aria-label="Apply for leave" className="panel" style={{ gap: 20 }}><div className="row between g12"><h2>Apply for leave</h2><IconButton icon="close" label="Close" right onClick={() => setOpen(undefined)} /></div>
          <LeaveForm balances={balances.data} approver={approver} onCancel={() => setOpen(undefined)} onSent={() => { setOpen(undefined); setSent(true); void requests.reload(); void balances.reload(); }} /></section>
      )}
      {sent && <Banner tone="good" title="Request sent">{approver ?? "HR"} decides it. We’ll let you know.</Banner>}
      <section className="stack g8"><h2>Your requests</h2>
        <Load from={requests} label="your requests">{(rows) => {
          const sorted = [...rows].sort((a, b) => b.from.localeCompare(a.from));
          const canCancel = (l: Leave) => l.status === "Pending" || (l.status === "Approved" && l.from > today);
          const undo = (l: Leave) => canCancel(l) && <Button kind="quiet" size={44} label={`Cancel ${l.leaveType} leave, ${dayRange(l.from, l.to)}`} onClick={() => setCancelling(l)}>Cancel</Button>;
          return sorted.length ? <Table label="Your requests" rows={sorted} rowKey={(l) => l.id} columns={[
            { head: "Leave", cell: (l) => <span className="stack"><strong>{l.leaveType}</strong>{(l.decisionNote || l.reason) && <span className="small muted">{l.decisionNote ? `“${l.decisionNote}”` : l.reason}</span>}</span>, width: "30%" }, { head: "Dates", cell: (l) => dayRange(l.from, l.to) }, { head: "Days", right: true, cell: (l) => l.days },
            { head: "Approver", cell: (l) => l.decidedByName || approver || "HR" }, { head: "Status", cell: (l) => <StatusTag status={l.status} /> }, { head: "Actions", hideHead: true, right: true, cell: undo },
          ]} phone={(l) => <><span className="stack grow"><strong>{l.leaveType}, {plural(l.days, "day")}</strong><span className="small muted">{dayRange(l.from, l.to)}</span></span><span className="line g8"><StatusTag status={l.status} />{undo(l)}</span></>} />
            : <State icon="calendar" title="No leave yet">Requests you send will show up here.</State>;
        }}</Load></section>
      {open === "fix" && <FixPunch approver={approver} onClose={() => setOpen(undefined)} onSent={() => void fixes.reload()} />}
      {cancelling && <Confirm title="Cancel this leave?" yes="Cancel leave" busy="Cancelling" no="Keep it" onClose={() => setCancelling(undefined)} onYes={async () => { await api.post(`/me/leave/${cancelling.id}/cancel`); await Promise.all([requests.reload(), balances.reload()]); }}>{cancelling.leaveType} leave, {dayRange(cancelling.from, cancelling.to)}. {plural(cancelling.days, "day goes", "days go")} back to your balance.</Confirm>}
    </>
  );
}

function FixPunch({ approver, onClose, onSent }: { approver: string | null; onClose: () => void; onSent: () => void }) {
  const toast = useToast();
  const [form, setForm] = useState({ date: addDays(todayInIndia(), -1), checkIn: "", checkOut: "", reason: "" });
  const set = (key: keyof typeof form) => (value: string) => setForm({ ...form, [key]: value });
  const save = useAction(async () => {
    if (!form.checkIn && !form.checkOut) throw wrong({ checkIn: "Enter the time you started, finished, or both." });
    await api.post("/me/attendance/corrections", { ...form, checkIn: form.checkIn || null, checkOut: form.checkOut || null });
    onSent(); onClose(); toast.done(`Sent to ${approver ?? "HR"}`);
  });
  const f = save.fields;
  return (
    <FormModal title="Fix a missed punch" onClose={onClose} action={save} submit="Send request" busy="Sending" fields={["date", "checkIn", "checkOut", "reason"]}>
      <DateField label="Day" value={form.date} max={todayInIndia()} onChange={set("date")} error={f.date} />
      <div className="grid" style={{ gridTemplateColumns: "repeat(2, minmax(0, 1fr))" }}><TextField label="Started" type="time" value={form.checkIn} onChange={set("checkIn")} error={f.checkIn} /><TextField label="Finished" type="time" value={form.checkOut} onChange={set("checkOut")} error={f.checkOut} /></div>
      <TextField label="What happened?" value={form.reason} onChange={set("reason")} error={f.reason} placeholder="A line is enough" maxLength={300} />
    </FormModal>
  );
}
