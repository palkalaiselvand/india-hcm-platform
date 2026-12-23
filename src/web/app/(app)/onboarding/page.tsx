"use client";
import { useRouter } from "next/navigation";
import { useState } from "react";
import { Avatar, Banner, Button, Load, PageHead, State, Tag } from "@/components/ui";
import { DateField, NameField, TextField, Tick } from "@/components/fields";
import { FormModal, useToast } from "@/components/overlays";
import { api } from "@/lib/api";
import { useAction, useData } from "@/lib/hooks";
import { day, daysBetween, firstName, plural, todayInIndia, weekday } from "@/lib/format";
import type { Employee, HrSummary, Named } from "@/lib/types";

type Joiner = { id: string; candidateName: string; email: string; department: string; designation: string; joiningDate: string; status: string; checklist: string[]; completed: string[] };
/** Stored name, what we call it, and who has to do it. "them" is the person joining. */
const ITEMS: Record<string, [string, string]> = {
  "PAN verified": ["PAN checked", "them"], "Aadhaar verified": ["Aadhaar checked", "them"], "Bank account added": ["Bank account added", "them"], "Offer letter signed": ["Offer letter signed", "them"],
  "Policy acknowledged": ["Policies accepted", "them"], "Laptop allocated": ["Laptop ready", "IT"], "Buddy assigned": ["Buddy chosen", "their manager"], "Manager intro done": ["Manager intro booked", "their manager"],
};
const label = (item: string) => ITEMS[item]?.[0] ?? item;

export default function Onboarding() {
  const joiners = useData<Joiner[]>("/onboarding");
  const [inviting, setInviting] = useState(false);
  const [chosen, setChosen] = useState("");
  const open = (joiners.data ?? []).filter((j) => j.status !== "Joined").sort((a, b) => a.joiningDate.localeCompare(b.joiningDate));
  const first = open[0]?.joiningDate;
  const same = open.filter((j) => j.joiningDate === first).length;
  const current = open.find((j) => j.id === chosen) ?? open[0];
  return (
    <>
      <PageHead title={!joiners.data ? "Onboarding" : open.length ? `${plural(open.length, "person is", "people are")} joining` : "Nobody is joining right now"} lead={first && `${same === open.length ? (same === 1 ? firstName(open[0].candidateName) : "They") : same === 1 ? firstName(open[0].candidateName) : `${same} of them`} ${same === 1 ? "starts" : "start"} on ${weekday(first)} ${day(first)}.`}>
        <Button icon="joiner" onClick={() => setInviting(true)}>Add a joiner</Button></PageHead>
      <Load from={joiners} label="joiners">{() => open.length ? <>
        <ul className="plain grid" style={{ gridTemplateColumns: "repeat(auto-fit, minmax(min(400px, 100%), 1fr))" }}>{open.map((j) => {
          const next = j.checklist.find((c) => !j.completed.includes(c));
          const done = j.completed.length, percent = Math.round((done / Math.max(1, j.checklist.length)) * 100);
          const who = next && (ITEMS[next]?.[1] === "them" ? firstName(j.candidateName) : ITEMS[next]?.[1]);
          const soon = daysBetween(todayInIndia(), j.joiningDate) <= 14;
          return <li key={j.id}><button type="button" className="panel joiner" aria-pressed={j.id === current?.id} onClick={() => setChosen(j.id)}><span className="line between g12"><span className="line g12"><Avatar name={j.candidateName} size={52} /><span className="stack"><strong>{j.candidateName}</strong><span className="small muted">{j.designation || j.department || "No job title"}</span></span></span><Tag tone={soon ? "check" : "grey"}>{day(j.joiningDate)}</Tag></span>
            <span className="stack g8"><span className="line between"><span className="semi">{done} of {j.checklist.length} done</span><span className="muted num">{percent}%</span></span><span className="bar" style={{ display: "block" }}><span style={{ width: `${percent}%` }} /></span></span><span>{next ? <><strong className="semi">Next:</strong> {label(next)}{who && `, with ${who}`}</> : <strong className="semi">Everything is done</strong>}</span></button></li>;
        })}</ul>
        {current && <Checklist key={current.id} j={current} onChanged={joiners.reload} />}</>
        : <State icon="joiner" title="No joiners yet" action={<Button size={44} onClick={() => setInviting(true)}>Add a joiner</Button>}>Add someone who accepted an offer, and tick things off before their first day.</State>}</Load>
      {inviting && <AddJoiner onClose={() => setInviting(false)} onSaved={joiners.reload} />}
    </>
  );
}

function Checklist({ j, onChanged }: { j: Joiner; onChanged: () => Promise<void> }) {
  const toast = useToast();
  const [joining, setJoining] = useState(false);
  const [busy, setBusy] = useState("");
  const name = firstName(j.candidateName);
  const tick = async (item: string, done: boolean) => { setBusy(item); try { await api.post(`/onboarding/${j.id}/checklist`, { item, done }); await onChanged(); } catch (e) { toast.failed((e as Error).message); } finally { setBusy(""); } };
  const noBank = j.checklist.includes("Bank account added") && !j.completed.includes("Bank account added");
  const theirs = j.checklist.filter((c) => !j.completed.includes(c) && ITEMS[c]?.[1] === "them").map((c) => label(c).toLowerCase());
  const mail = `mailto:${j.email}?subject=${encodeURIComponent("Before your first day")}&body=${encodeURIComponent(`Hi ${name},\n\nBefore you start on ${day(j.joiningDate)}, we still need:\n${theirs.map((t) => `- ${t}`).join("\n")}\n`)}`;
  return (
    <section className="panel outline" aria-label={`Checklist for ${j.candidateName}`}><div className="row between g12"><div className="stack g2"><h2>{j.candidateName}</h2><p className="muted">{j.designation && `${j.designation}, `}{daysBetween(todayInIndia(), j.joiningDate) < 0 ? "started" : "starts"} {weekday(j.joiningDate)} {day(j.joiningDate)}</p></div>
      <div className="row g10">{theirs.length > 0 && <Button kind="second" size={44} icon="message" href={mail}>Email {name}</Button>}<Button size={44} icon="check" onClick={() => setJoining(true)}>{name} has joined</Button></div></div>
      <div className="grid" style={{ gridTemplateColumns: "repeat(auto-fit, minmax(min(280px, 100%), 1fr))", gap: 8 }}>{j.checklist.map((c) => <Tick key={c} checked={j.completed.includes(c)} disabled={busy === c} onChange={(on) => void tick(c, on)}>{label(c)}</Tick>)}</div>
      {noBank && <Banner tone="check" title={`${name} can’t be paid without a bank account`}>Add it on their profile once they’ve joined, before the first payroll.</Banner>}
      {joining && <Join j={j} onClose={() => setJoining(false)} />}
    </section>
  );
}

function Join({ j, onClose }: { j: Joiner; onClose: () => void }) {
  const router = useRouter();
  const toast = useToast();
  const summary = useData<HrSummary>("/hr/summary");
  const [typed, setTyped] = useState<string>();
  const code = typed ?? summary.data?.nextCode ?? "";
  const save = useAction(async () => { const e = await api.post<Employee>(`/onboarding/${j.id}/join`, { employeeCode: code }); toast.done(`${firstName(j.candidateName)} is on the team`); router.push(`/people/${e.id}?tab=pay`); });
  return <FormModal title={`Welcome ${firstName(j.candidateName)}`} onClose={onClose} action={save} submit="Add to the team" busy="Adding" fields={["employeeCode"]}><p>This adds them to People. Next, set their salary and bank account.</p><TextField label="Employee code" value={code} onChange={setTyped} error={save.fields.employeeCode} hint="The next free one. Change it if you need to." maxLength={30} /></FormModal>;
}

function AddJoiner({ onClose, onSaved }: { onClose: () => void; onSaved: () => Promise<void> }) {
  const toast = useToast();
  const departments = useData<Named[]>("/departments");
  const [form, setForm] = useState({ candidateName: "", email: "", designation: "", department: "", joiningDate: "" });
  const set = (key: keyof typeof form) => (value: string) => setForm({ ...form, [key]: value });
  const save = useAction(async () => { await api.post("/onboarding", { ...form, joiningDate: form.joiningDate || null }); await onSaved(); toast.done(`${firstName(form.candidateName)} added`); onClose(); });
  const f = save.fields;
  return (
    <FormModal title="Add a joiner" onClose={onClose} action={save} submit="Add joiner" busy="Adding" fields={Object.keys(form)} wide>
      <div className="grid cols-2"><TextField label="Name" value={form.candidateName} onChange={set("candidateName")} error={f.candidateName} maxLength={120} autoFocus /><TextField label="Email" type="email" value={form.email} onChange={set("email")} error={f.email} />
        <TextField label="Job title" value={form.designation} onChange={set("designation")} error={f.designation} maxLength={80} /><NameField label="Department" value={form.department} onChange={set("department")} names={(departments.data ?? []).map((d) => d.name)} error={f.department} /><DateField label="First day" value={form.joiningDate} onChange={set("joiningDate")} error={f.joiningDate} /></div>
    </FormModal>
  );
}
