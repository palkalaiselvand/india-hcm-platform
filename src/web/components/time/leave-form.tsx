"use client";
import { useState } from "react";
import { Banner, Button } from "@/components/ui";
import { DateField, FormError, SelectField, TextField } from "@/components/fields";
import { MonthPicker } from "./month-picker";
import { useSession } from "@/lib/session";
import { api, query } from "@/lib/api";
import { useAction, useData, wrong } from "@/lib/hooks";
import { byDate } from "@/lib/calendar";
import { firstName, plural } from "@/lib/format";
import type { Balance, Holiday } from "@/lib/types";

const FIELDS = ["leaveType", "from", "to", "reason"];

/** Asking for leave. A phone gets big cards and a calendar; a computer gets a compact row of fields. */
export function LeaveForm({ phone, balances, approver, onSent, onCancel }: { phone?: boolean; balances: Balance[]; approver: string | null; onSent: () => void; onCancel?: () => void }) {
  const { me } = useSession();
  const [type, setType] = useState("Casual");
  const [from, setFrom] = useState("");
  const [to, setTo] = useState("");
  const [reason, setReason] = useState("");
  const counted = useData<{ days: number }>(from && to && to >= from ? `/me/leave/days${query({ from, to })}` : null);
  const year = (from || new Date().toISOString()).slice(0, 4);
  const holidays = useData<Holiday[]>(phone ? `/me/holidays${query({ year })}` : null);
  const days = from && to >= from ? counted.data?.days : undefined;
  const chosen = balances.find((b) => b.leaveType === type);
  const left = (b: Balance) => b.balance - b.waiting;
  const after = chosen && days !== undefined ? left(chosen) - days : 0;
  const decides = approver ?? "HR";

  const send = useAction(async () => {
    if (!from) throw wrong({ [phone ? "to" : "from"]: "Choose the first day." });
    await api.post("/me/leave", { leaveType: type, from, to: to || from, reason });
    onSent();
  });
  const f = send.fields;
  const summary = days === undefined ? null : days === 0 ? <Banner tone="check" title="No working days">These dates are weekends or holidays.</Banner>
    : type === "Unpaid" ? <Banner tone="check" title={plural(days, "working day")}>Unpaid leave reduces that month’s salary. {decides} approves it.</Banner>
      : after < 0 ? <Banner tone="problem" title={`${plural(days, "working day")}, but only ${left(chosen!)} left`}>Take fewer days or choose another type.</Banner>
        : <Banner tone="good" title={plural(days, "working day")}>You will have {plural(after, `${type.toLowerCase()} day`)} left. {decides} approves it.</Banner>;

  if (phone) {
    return (
      <form className="stack g20" onSubmit={send.submit} noValidate>
        <div className="line g8" role="group" aria-label="Type of leave">{balances.map((b) => (
          <button key={b.leaveType} type="button" className="type-card" aria-pressed={type === b.leaveType} onClick={() => setType(b.leaveType)}><strong>{b.leaveType}</strong><span className="small">{b.quota ? `${left(b)} left` : "No pay"}</span></button>
        ))}</div>
        {f.leaveType && <p role="alert" className="error">{f.leaveType}</p>}
        <MonthPicker from={from} to={to} onChange={(a, b) => { setFrom(a); setTo(b); }} holidays={byDate(holidays.data)} weekend={me.weekend} />
        {(f.from ?? f.to) && <p role="alert" className="error">{f.from ?? f.to}</p>}
        {summary}
        <TextField label="Reason" value={reason} onChange={setReason} placeholder="A line is enough" error={f.reason} maxLength={300} />
        <FormError action={send} fields={FIELDS} />
        <Button type="submit" size={56} full busy={send.busy}>{send.busy ? "Sending" : `Send to ${approver ? firstName(approver) : "HR"}`}</Button>
      </form>
    );
  }
  return (
    <form className="stack g20" onSubmit={send.submit} noValidate>
      <div className="grid" style={{ gridTemplateColumns: "repeat(auto-fit, minmax(min(240px, 100%), 1fr))" }}>
        <SelectField label="Type" value={type} onChange={setType} options={balances.map((b) => [b.leaveType, b.quota ? `${b.leaveType}, ${left(b)} left` : b.leaveType])} error={f.leaveType} />
        <DateField label="First day" value={from} onChange={(v) => { setFrom(v); if (!to || to < v) setTo(v); }} error={f.from} />
        <DateField label="Last day" value={to} min={from} onChange={setTo} error={f.to} />
        <TextField label="Reason" value={reason} onChange={setReason} placeholder="A line is enough" error={f.reason} maxLength={300} />
      </div>
      {summary}<FormError action={send} fields={FIELDS} />
      <div className="row g10"><Button type="submit" busy={send.busy}>{send.busy ? "Sending" : "Send request"}</Button>{onCancel && <Button kind="quiet" onClick={onCancel}>Cancel</Button>}</div>
    </form>
  );
}
