"use client";
import { useState } from "react";
import { Banner, Button, IconButton, Load, PageHead, State, Table, Tag } from "@/components/ui";
import { DateField, SelectField, TextField } from "@/components/fields";
import { FormModal, useToast } from "@/components/overlays";
import { useSession } from "@/lib/session";
import { api } from "@/lib/api";
import { useAction, useData, wrong } from "@/lib/hooks";
import { isWeekend } from "@/lib/calendar";
import { clockTime, day, plural, todayInIndia, weekday } from "@/lib/format";
import type { Holiday } from "@/lib/types";

type Shift = { id: string; name: string; start: string; end: string; graceMinutes: number };
const COLOURS = ["var(--brand)", "var(--marigold)", "#3e7cb8"];
const hour = (time: string) => { const [h, m] = time.split(":").map(Number); return h + m / 60; };

export default function Calendar() {
  const { me, can } = useSession();
  const wide = can("employee.read"), edits = can("employee.write");
  const toast = useToast();
  const [year, setYear] = useState(Number(todayInIndia().slice(0, 4)));
  const holidays = useData<Holiday[]>(`${wide ? "/holidays" : "/me/holidays"}?year=${year}`);
  const shifts = useData<Shift[]>(wide ? "/shifts" : null);
  const [adding, setAdding] = useState<"holiday" | "shift">();
  const [busy, setBusy] = useState(false);
  const seed = async () => { setBusy(true); try { await api.post(`/holidays/seed-india/${year}`); await holidays.reload(); toast.done(`Common holidays for ${year} added`); } catch (e) { toast.failed((e as Error).message); } finally { setBusy(false); } };
  const lost = (holidays.data ?? []).filter((h) => isWeekend(h.date, me.weekend)).length;
  return (
    <>
      <PageHead title={wide ? "Holidays and shifts" : "Holidays"} lead="Leave requests skip these days automatically.">{edits && <Button icon="plus" onClick={() => setAdding("holiday")}>Add holiday</Button>}</PageHead>
      <div className="row top g40">
        <section className="stack g8" style={{ flex: "3 1 440px" }}><div className="line between g12"><h2>{year}</h2><div className="line g4"><IconButton icon="back" label="Previous year" onClick={() => setYear(year - 1)} /><IconButton icon="next" label="Next year" right onClick={() => setYear(year + 1)} /></div></div>
          <Load from={holidays} label="holidays">{(rows) => rows.length ? <Table label={`Holidays in ${year}`} rows={[...rows].sort((a, b) => a.date.localeCompare(b.date))} rowKey={(h) => h.id} columns={[{ head: "Holiday", width: "44%", cell: (h) => <strong>{h.name}</strong> }, { head: "Date", width: "30%", cell: (h) => `${weekday(h.date)} ${day(h.date)}` }, { head: "For", cell: kind }]} phone={(h) => <><span className="stack grow"><strong>{h.name}</strong><span className="small muted">{weekday(h.date)} {day(h.date)}</span></span>{h.kind === "Optional" && kind(h)}</>} />
            : <State icon="calendar" title={`No holidays in ${year} yet`} action={edits && <Button size={44} busy={busy} onClick={() => void seed()}>Add the common ones</Button>}>{edits ? "Start with the national and common festival days, then add your state’s." : "HR hasn’t added them yet."}</State>}</Load>
          {lost > 0 && <Banner tone="info" title={`${lost} of these ${lost === 1 ? "falls" : "fall"} on a weekend`}>{edits ? "Add festival days so people still get enough time off." : lost === 1 ? "That day is already off." : "Those days are already off."}</Banner>}</section>
        {wide && <section className="stack g16" style={{ flex: "2 1 320px" }}><div className="line between g12"><h2>Shifts</h2>{edits && <Button kind="second" size={44} icon="plus" onClick={() => setAdding("shift")}>Add shift</Button>}</div>
          <Load from={shifts} label="shifts">{(rows) => rows.length ? <ul className="plain stack g16">{rows.map((s, i) => { const from = hour(s.start), to = hour(s.end); const parts = to > from ? [[from, to]] : [[from, 24], [0, to]]; return (
            <li key={s.id} className="panel" style={{ gap: 12, padding: 20 }}><strong className="item">{s.name}</strong><div style={{ position: "relative", height: 14, borderRadius: 99, background: "var(--track)" }} aria-hidden="true">{parts.map(([a, b]) => <span key={a} style={{ position: "absolute", top: 0, height: 14, borderRadius: 99, background: COLOURS[i % 3], left: `${(a / 24) * 100}%`, width: `${((b - a) / 24) * 100}%` }} />)}</div><span>{clockTime(s.start)} to {clockTime(s.end)}, {plural(s.graceMinutes, "minute")} grace</span></li>); })}</ul>
            : <State icon="clock" title="No shifts yet">Add the hours people work.</State>}</Load></section>}
      </div>
      {adding === "holiday" && <AddHoliday year={year} onClose={() => setAdding(undefined)} onSaved={holidays.reload} />}
      {adding === "shift" && <AddShift onClose={() => setAdding(undefined)} onSaved={shifts.reload} />}
    </>
  );
}
const kind = (h: Holiday) => (h.kind === "Optional" ? <Tag tone="info">Optional</Tag> : "Everyone");

function AddHoliday({ year, onClose, onSaved }: { year: number; onClose: () => void; onSaved: () => Promise<void> }) {
  const toast = useToast();
  const [form, setForm] = useState({ name: "", date: "", kind: "Public" });
  const save = useAction(async () => { if (!form.date) throw wrong({ date: "Choose a date." }); await api.post("/holidays", form); await onSaved(); toast.done(`${form.name.trim()} added`); onClose(); });
  const f = save.fields;
  return <FormModal title="Add holiday" onClose={onClose} action={save} submit="Add holiday" busy="Adding" fields={Object.keys(form)}><TextField label="Holiday" value={form.name} onChange={(name) => setForm({ ...form, name })} error={f.name} placeholder="Kannada Rajyotsava" maxLength={80} autoFocus /><DateField label="Date" value={form.date} min={`${year}-01-01`} onChange={(date) => setForm({ ...form, date })} error={f.date} /><SelectField label="For" value={form.kind} onChange={(k) => setForm({ ...form, kind: k })} options={[["Public", "Everyone"], ["Optional", "Optional, people choose"]]} error={f.kind} /></FormModal>;
}
function AddShift({ onClose, onSaved }: { onClose: () => void; onSaved: () => Promise<void> }) {
  const toast = useToast();
  const [form, setForm] = useState({ name: "", start: "09:00", end: "18:00", graceMinutes: "15" });
  const save = useAction(async () => { if (!form.start || !form.end) throw wrong({ [form.start ? "end" : "start"]: "Choose a time." }); await api.post("/shifts", { ...form, graceMinutes: Number(form.graceMinutes) || 0 }); await onSaved(); toast.done(`${form.name.trim()} shift added`); onClose(); });
  const f = save.fields;
  return <FormModal title="Add shift" onClose={onClose} action={save} submit="Add shift" busy="Adding" fields={Object.keys(form)}><TextField label="Name" value={form.name} onChange={(name) => setForm({ ...form, name })} error={f.name} placeholder="Early support" maxLength={80} autoFocus /><div className="grid" style={{ gridTemplateColumns: "repeat(2, minmax(0, 1fr))" }}><TextField label="Starts" type="time" value={form.start} onChange={(start) => setForm({ ...form, start })} error={f.start} /><TextField label="Ends" type="time" value={form.end} onChange={(end) => setForm({ ...form, end })} error={f.end} /></div>
    <TextField label="Late after" inputMode="numeric" suffix="minutes" value={form.graceMinutes} onChange={(graceMinutes) => setForm({ ...form, graceMinutes })} error={f.graceMinutes} maxLength={3} /></FormModal>;
}
