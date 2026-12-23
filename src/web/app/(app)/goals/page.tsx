"use client";
import { useState } from "react";
import { Button, Load, PageHead, Person, State, Switcher, Table } from "@/components/ui";
import { DateField, PersonField, SelectField, TextArea, TextField, type PersonOption } from "@/components/fields";
import { FormModal, useToast } from "@/components/overlays";
import { useSession } from "@/lib/session";
import { api } from "@/lib/api";
import { useAction, useData, wrong } from "@/lib/hooks";
import { fullDay, toNumber } from "@/lib/format";
import type { Goal } from "@/lib/types";

type Review = { id: string; employeeCode: string; employeeName: string; department: string; cycle: string; selfRating: number; managerRating: number; comments: string };

export default function Goals() {
  const { me, can } = useSession();
  const wide = can("employee.read");
  const sets = can("leave.approve");
  const [view, setView] = useState<"goals" | "reviews" | "mine">(wide ? "goals" : "mine");
  const goals = useData<Goal[]>(view === "reviews" ? null : view === "mine" ? "/me/goals" : "/goals");
  const reviews = useData<Review[]>(view === "reviews" ? "/reviews" : null);
  const [open, setOpen] = useState<"goal" | "review">();
  const [changing, setChanging] = useState<Goal>();
  const mine = view === "mine";
  const groups = (rows: Goal[]) => { const all = new Map<string, Goal[]>(); for (const g of rows) all.set(g.department || "Everyone", [...(all.get(g.department || "Everyone") ?? []), g]); return [...all].sort(([a], [b]) => a.localeCompare(b)); };
  const list = (rows: Goal[]) => <ul className="plain stack">{rows.map((g) => (
    <li key={g.id} className="stack g12" style={{ padding: "20px 0", borderTop: "1px solid var(--line)" }}><div className="row between g12"><div className="stack"><strong className="item">{g.title}</strong><span className="muted">{g.employeeName && `${g.employeeName}, `}{g.employeeName ? "worth" : "Worth"} {g.weightage}% of the review</span>{g.description && <span className="break">{g.description}</span>}</div><span className="muted">Due {fullDay(g.dueDate)}</span></div>
      <div className="line g12"><div className="grow"><div className="bar" style={{ height: 12 }} role="progressbar" aria-label={`Progress on ${g.title}`} aria-valuemin={0} aria-valuemax={100} aria-valuenow={g.progress}><span style={{ width: `${g.progress}%`, background: g.progress < 50 ? "var(--marigold)" : undefined }} /></div></div><strong className="num" style={{ width: 48, textAlign: "right" }}>{g.progress}%</strong>
        {(mine || g.canChange) && <Button kind="quiet" size={44} label={`Update ${g.title}`} onClick={() => setChanging(g)}>Update</Button>}</div></li>))}</ul>;
  return (
    <>
      <PageHead title="Goals and reviews" lead={wide ? "Goals for one person add up to 100% or less." : "What you’re working towards this year."}>{sets && (view === "reviews" ? <Button icon="plus" onClick={() => setOpen("review")}>Add review</Button> : view === "goals" && <Button icon="plus" onClick={() => setOpen("goal")}>Add goal</Button>)}</PageHead>
      {wide && <Switcher label="Views" value={view} onChange={setView} options={[["goals", "Goals"], ["reviews", "Reviews"], ...(me.employeeCode ? [["mine", "Mine"] as const] : [])]} />}
      {view === "reviews" ? <Load from={reviews} label="reviews">{(rows) => rows.length ? <Table label="Reviews" rows={rows} rowKey={(r) => r.id} columns={[
        { head: "Person", width: "28%", cell: (r) => <Person name={r.employeeName} detail={r.department} /> }, { head: "Period", cell: (r) => r.cycle }, { head: "Own rating", right: true, cell: (r) => `${r.selfRating} of 5` }, { head: "Manager’s rating", right: true, cell: (r) => <strong>{r.managerRating} of 5</strong> }, { head: "Comments", width: "32%", cell: (r) => r.comments || <span className="muted">None</span> },
      ]} phone={(r) => <><span className="stack grow"><strong>{r.employeeName}</strong><span className="small muted">{r.cycle}{r.comments && `. ${r.comments}`}</span></span><strong className="num">{r.managerRating} of 5</strong></>} /> : <State icon="target" title="No reviews yet">Reviews you write will show up here.</State>}</Load>
        : <Load from={goals} label="goals">{(rows) => !rows.length ? <State icon="target" title="No goals yet" action={sets && !mine && <Button size={44} onClick={() => setOpen("goal")}>Add goal</Button>}>{mine ? "Your manager sets them with you. They’ll show up here." : "Agree one or two with each person, with a date."}</State> : mine ? list(rows) : <div className="stack g36">{groups(rows).map(([name, items]) => <section key={name} className="stack g8"><h2>{name}</h2>{list(items)}</section>)}</div>}</Load>}
      {open === "goal" && <AddGoal onClose={() => setOpen(undefined)} onSaved={goals.reload} />}
      {open === "review" && <AddReview onClose={() => setOpen(undefined)} onSaved={reviews.reload} />}
      {changing && <Progress goal={changing} path={mine ? `/me/goals/${changing.id}/progress` : `/goals/${changing.id}/progress`} onClose={() => setChanging(undefined)} onSaved={goals.reload} />}
    </>
  );
}

function Progress({ goal, path, onClose, onSaved }: { goal: Goal; path: string; onClose: () => void; onSaved: () => Promise<void> }) {
  const toast = useToast();
  const [value, setValue] = useState(goal.progress);
  const save = useAction(async () => { await api.post(path, { progress: value }); await onSaved(); toast.saved("Progress saved"); onClose(); });
  return <FormModal title="How far along is it?" onClose={onClose} action={save} submit="Save progress" busy="Saving" fields={["progress"]}><p>{goal.title}</p><label className="stack g8"><span className="line between"><span className="semi">Progress</span><strong className="num h3">{value}%</strong></span><input type="range" className="range" min={0} max={100} step={5} value={value} onChange={(e) => setValue(Number(e.target.value))} aria-valuetext={`${value}%`} /></label></FormModal>;
}

function AddGoal({ onClose, onSaved }: { onClose: () => void; onSaved: () => Promise<void> }) {
  const toast = useToast();
  const [person, setPerson] = useState<PersonOption | null>(null);
  const [form, setForm] = useState({ title: "", weightage: "", dueDate: "" });
  const save = useAction(async () => {
    const missing = { ...(!person && { employeeCode: "Choose a person." }), ...(!form.dueDate && { dueDate: "Choose a date." }) };
    if (Object.keys(missing).length) throw wrong(missing as Record<string, string>);
    await api.post("/goals", { employeeCode: person!.employeeCode, title: form.title, weightage: Math.round(toNumber(form.weightage) ?? 0), dueDate: form.dueDate }); await onSaved(); toast.done("Goal added"); onClose();
  });
  const f = save.fields;
  return <FormModal title="Add goal" onClose={onClose} action={save} submit="Add goal" busy="Adding" fields={["employeeCode", "title", "weightage", "dueDate"]}><PersonField label="Person" value={person} onChange={setPerson} error={f.employeeCode} /><TextField label="Goal" value={form.title} onChange={(title) => setForm({ ...form, title })} error={f.title} placeholder="Cut checkout errors to under 1%" maxLength={200} />
    <div className="grid" style={{ gridTemplateColumns: "repeat(2, minmax(0, 1fr))" }}><TextField label="Worth" inputMode="numeric" suffix="%" value={form.weightage} onChange={(weightage) => setForm({ ...form, weightage })} error={f.weightage} maxLength={3} /><DateField label="Due" value={form.dueDate} onChange={(dueDate) => setForm({ ...form, dueDate })} error={f.dueDate} /></div></FormModal>;
}

const RATINGS: [string, string][] = [["5", "5, far above what we asked"], ["4", "4, above what we asked"], ["3", "3, what we asked"], ["2", "2, needs some help"], ["1", "1, well below"]];
function AddReview({ onClose, onSaved }: { onClose: () => void; onSaved: () => Promise<void> }) {
  const toast = useToast();
  const [person, setPerson] = useState<PersonOption | null>(null);
  const [form, setForm] = useState({ cycle: "", self: "3", manager: "3", comments: "" });
  const save = useAction(async () => {
    if (!person) throw wrong({ employeeCode: "Choose a person." });
    await api.post("/reviews", { employeeCode: person.employeeCode, cycle: form.cycle, selfRating: Number(form.self), managerRating: Number(form.manager), comments: form.comments }); await onSaved(); toast.done("Review saved"); onClose();
  });
  const f = save.fields;
  return <FormModal title="Add review" onClose={onClose} action={save} submit="Save review" busy="Saving" fields={["employeeCode", "cycle", "selfRating", "managerRating", "comments"]} wide><div className="grid cols-2"><PersonField label="Person" value={person} onChange={setPerson} error={f.employeeCode} /><TextField label="Period" value={form.cycle} onChange={(cycle) => setForm({ ...form, cycle })} error={f.cycle} placeholder="Year end 2026" maxLength={40} />
    <SelectField label="Their own rating" value={form.self} onChange={(self) => setForm({ ...form, self })} options={RATINGS} error={f.selfRating} /><SelectField label="Your rating" value={form.manager} onChange={(manager) => setForm({ ...form, manager })} options={RATINGS} error={f.managerRating} /></div><TextArea label="Comments" value={form.comments} onChange={(comments) => setForm({ ...form, comments })} error={f.comments} maxLength={2000} /></FormModal>;
}
