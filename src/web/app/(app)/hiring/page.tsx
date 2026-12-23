"use client";
import { useState } from "react";
import { Button, Load, PageHead, Person, State, Tag } from "@/components/ui";
import { DateField, MoneyField, NameField, SelectField, TextField } from "@/components/fields";
import { Confirm, FormModal, Menu, useToast, type MenuItem } from "@/components/overlays";
import { api } from "@/lib/api";
import { useAction, useData } from "@/lib/hooks";
import { addDays, firstName, plural, shortRupees, toNumber, todayInIndia } from "@/lib/format";
import type { Named, Place } from "@/lib/types";

type Job = { id: string; title: string; department: string; location: string; openings: number; status: string };
type Candidate = { id: string; name: string; email: string; stage: string; expectedCtc: number };
const STAGES: [string, string][] = [["Applied", ""], ["Screening", "info"], ["Interview", "violet"], ["Offer", "check"], ["Hired", "good"]];

export default function Hiring() {
  const toast = useToast();
  const jobs = useData<{ job: Job; pipeline: Record<string, number> }[]>("/jobs");
  const [jobId, setJobId] = useState("");
  const [open, setOpen] = useState<"job" | "candidate" | "close">();
  const [hiring, setHiring] = useState<Candidate>();
  const all = [...(jobs.data ?? [])].sort((a, b) => Number(b.job.status === "Open") - Number(a.job.status === "Open"));
  const current = all.find((j) => j.job.id === jobId) ?? all[0];
  const job = current?.job;
  const candidates = useData<Candidate[]>(job ? `/jobs/${job.id}/candidates` : null);
  const count = (p: Record<string, number>) => Object.entries(p).reduce((sum, [stage, n]) => sum + (stage === "Rejected" ? 0 : n), 0);
  const reload = async () => { await Promise.all([jobs.reload(), candidates.reload()]); };
  const move = async (c: Candidate, stage: string) => { try { await api.post(`/candidates/${c.id}/stage`, { stage }); await reload(); toast.done(stage === "Rejected" ? `${c.name} turned down` : `${c.name} moved to ${stage}`, () => api.post(`/candidates/${c.id}/stage`, { stage: c.stage }).then(reload)); } catch (e) { toast.failed((e as Error).message); } };
  const setStatus = async (status: string) => { await api.post(`/jobs/${job!.id}/status`, { status }); await reload(); toast.done(status === "Open" ? "Job opened again" : "Job closed"); };
  const menu = (c: Candidate): MenuItem[] => [
    { label: `Email ${firstName(c.name)}`, icon: "message", onClick: () => { window.location.href = `mailto:${c.email}`; } },
    ...STAGES.filter(([s]) => s !== c.stage && s !== "Hired").map(([s]) => ({ label: `Move to ${s}`, icon: "next" as const, onClick: () => void move(c, s) })),
    { label: "Hire", icon: "check", onClick: () => setHiring(c) }, { label: "Turn down", icon: "close", risky: true, onClick: () => void move(c, "Rejected") },
  ];
  const rejected = (candidates.data ?? []).filter((c) => c.stage === "Rejected").length;
  return (
    <>
      <PageHead title={job?.title ?? "Hiring"} lead={job && `${plural(job.openings, "opening")}${job.location && ` in ${job.location}`}${job.department && `, ${job.department}`}.`}>
        <Button kind={job ? "second" : "main"} icon="briefcase" onClick={() => setOpen("job")}>Open a job</Button>{job?.status === "Open" && <Button icon="plus" onClick={() => setOpen("candidate")}>Add candidate</Button>}</PageHead>
      <Load from={jobs} label="jobs">{() => job ? <>
        <div className="row g12" style={{ alignItems: "flex-end" }}><div style={{ flex: "0 1 360px", minWidth: 0 }}><SelectField label="Job" value={job.id} onChange={setJobId} options={all.map((j) => [j.job.id, `${j.job.title}, ${j.job.status === "Open" ? plural(count(j.pipeline), "person", "people") : "closed"}`])} /></div>
          {job.status === "Open" ? <Button kind="quiet" onClick={() => setOpen("close")}>Close this job</Button> : <><Tag tone="grey">Closed</Tag><Button kind="quiet" onClick={() => void setStatus("Open").catch((e: Error) => toast.failed(e.message))}>Open again</Button></>}</div>
        <Load from={candidates} label="candidates">{(rows) => (
          <div className="board" role="region" aria-label="Candidates by stage" tabIndex={0}><ul className="plain">{STAGES.map(([stage, tone]) => { const here = rows.filter((c) => c.stage === stage); return (
            <li key={stage} className={`panel ${tone}`} style={{ gap: 12, padding: 12 }}><div className="line between" style={{ padding: "8px 8px 0" }}><h2 className="item">{stage}</h2><strong className="num">{here.length}</strong></div>
              <ul className="plain stack g8">{here.map((c) => <li key={c.id} className="stack g8" style={{ padding: 16, borderRadius: 16, background: "var(--page)", color: "var(--text)" }}><Person name={c.name} /><div className="line between g4" style={{ minHeight: 44 }}><span className="small muted">{c.expectedCtc ? `Wants ${shortRupees(c.expectedCtc)}` : "Pay not discussed"}</span>{stage !== "Hired" && <Menu label={`Actions for ${c.name}`} items={menu(c)} />}</div></li>)}
                {!here.length && <li className="small muted" style={{ padding: "4px 8px 12px" }}>Nobody here</li>}</ul></li>); })}</ul></div>
        )}</Load>{rejected > 0 && <p className="muted">{plural(rejected, "candidate")} turned down.</p>}</>
        : <State icon="briefcase" title="No jobs yet" action={<Button size={44} onClick={() => setOpen("job")}>Open a job</Button>}>Open a job to keep track of who applied and where they are.</State>}</Load>
      {open === "job" && <OpenJob onClose={() => setOpen(undefined)} onSaved={async (id) => { await jobs.reload(); setJobId(id); }} />}
      {open === "candidate" && job && <AddCandidate job={job} onClose={() => setOpen(undefined)} onSaved={reload} />}
      {open === "close" && job && <Confirm title={`Close ${job.title}?`} yes="Close job" busy="Closing" no="Keep it open" onClose={() => setOpen(undefined)} onYes={() => setStatus("Closed")}>You can’t add candidates to a closed job. The people already here stay, and you can open it again.</Confirm>}
      {hiring && <Hire c={hiring} onClose={() => setHiring(undefined)} onSaved={reload} />}
    </>
  );
}

function OpenJob({ onClose, onSaved }: { onClose: () => void; onSaved: (id: string) => Promise<void> }) {
  const toast = useToast();
  const departments = useData<Named[]>("/departments");
  const places = useData<Place[]>("/locations");
  const [form, setForm] = useState({ title: "", department: "", location: "", openings: "1" });
  const set = (key: keyof typeof form) => (value: string) => setForm({ ...form, [key]: value });
  const save = useAction(async () => { const job = await api.post<Job>("/jobs", { ...form, openings: toNumber(form.openings) ?? 0 }); await onSaved(job.id); toast.done("Job opened"); onClose(); });
  const f = save.fields;
  return <FormModal title="Open a job" onClose={onClose} action={save} submit="Open job" busy="Opening" fields={Object.keys(form)}><TextField label="Job title" value={form.title} onChange={set("title")} error={f.title} maxLength={120} autoFocus /><NameField label="Department" value={form.department} onChange={set("department")} names={(departments.data ?? []).map((d) => d.name)} error={f.department} />
    <NameField label="Place" value={form.location} onChange={set("location")} names={(places.data ?? []).map((p) => p.name)} error={f.location} /><TextField label="Openings" inputMode="numeric" value={form.openings} onChange={set("openings")} error={f.openings} maxLength={4} /></FormModal>;
}

function AddCandidate({ job, onClose, onSaved }: { job: Job; onClose: () => void; onSaved: () => Promise<void> }) {
  const toast = useToast();
  const [form, setForm] = useState({ name: "", email: "", expected: "" });
  const save = useAction(async () => { await api.post(`/jobs/${job.id}/candidates`, { name: form.name, email: form.email, expectedCtc: toNumber(form.expected) }); await onSaved(); toast.done(`${form.name.trim()} added`); onClose(); });
  const f = save.fields;
  return <FormModal title="Add candidate" onClose={onClose} action={save} submit="Add candidate" busy="Adding" fields={["name", "email", "expectedCtc"]}><TextField label="Name" value={form.name} onChange={(name) => setForm({ ...form, name })} error={f.name} maxLength={120} autoFocus /><TextField label="Email" type="email" value={form.email} onChange={(email) => setForm({ ...form, email })} error={f.email} />
    <MoneyField label="Expected yearly pay (optional)" value={form.expected} onChange={(expected) => setForm({ ...form, expected })} error={f.expectedCtc} /></FormModal>;
}

function Hire({ c, onClose, onSaved }: { c: Candidate; onClose: () => void; onSaved: () => Promise<void> }) {
  const toast = useToast();
  const [date, setDate] = useState(addDays(todayInIndia(), 14));
  const save = useAction(async () => { await api.post(`/candidates/${c.id}/stage`, { stage: "Hired", joiningDate: date || null }); await onSaved(); toast.done(`${firstName(c.name)} hired. Onboarding has started.`); onClose(); });
  return <FormModal title={`Hire ${c.name}?`} onClose={onClose} action={save} submit={`Hire ${firstName(c.name)}`} busy="Hiring" cancel="Not yet" fields={["joiningDate"]}><p>This starts their onboarding checklist. It can’t be undone.</p><DateField label="First day" value={date} onChange={setDate} error={save.fields.joiningDate} /></FormModal>;
}
