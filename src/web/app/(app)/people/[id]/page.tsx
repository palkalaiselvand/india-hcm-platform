"use client";
import Link from "next/link";
import { useParams, useRouter, useSearchParams } from "next/navigation";
import { useState } from "react";
import { Avatar, Button, Load, Progress, State, StatusTag, Switcher, Table, Tag } from "@/components/ui";
import { Icon } from "@/components/icon";
import { DateField, RadioField } from "@/components/fields";
import { Confirm, FormModal, Menu, useToast, type MenuItem } from "@/components/overlays";
import { PayTab } from "@/components/people/pay-tab";
import { InviteLink, type Invited } from "@/components/invite-link";
import { useSession } from "@/lib/session";
import { api, query } from "@/lib/api";
import { useAction, useData, useTitle } from "@/lib/hooks";
import { day, dayRange, daysBetween, firstName, fullDay, plural, todayInIndia } from "@/lib/format";
import { EMPLOYMENT, type Asset, type Balance, type EmployeeDetail, type Goal, type Leave, type PersonDocument } from "@/lib/types";

type Tab = "pay" | "profile" | "leave" | "goals" | "documents" | "assets";

export default function PersonPage() {
  const { id } = useParams<{ id: string }>();
  const { can } = useSession();
  const router = useRouter();
  const asked = useSearchParams().get("tab");
  const person = useData<EmployeeDetail>(`/employees/${id}`);
  const tabs = ([["pay", "Pay"], ["profile", "Profile"], ["leave", "Leave"], ["goals", "Goals"], ["documents", "Documents"], ["assets", "Assets"]] as [Tab, string][])
    .filter(([key]) => key === "pay" ? can("payroll.read", "salary.write") : key === "documents" ? can("employee.write", "paydetails.manage") : true);
  const tab = tabs.find(([key]) => key === asked)?.[0] ?? tabs[0][0];
  const name = person.data?.fullName;
  useTitle(name);
  return (
    <>
      <div className="stack g8"><Link className="link" href="/people" style={{ alignSelf: "flex-start" }}><Icon name="back" size={18} />People</Link>
        {person.data && <Head person={person.data} onChanged={person.reload} />}</div>
      <Load from={person} label="this person">{(p) => (
        <>
          <Switcher label="Profile sections" value={tab} options={tabs} onChange={(t) => router.replace(`/people/${id}?tab=${t}`, { scroll: false })} />
          {tab === "pay" && <PayTab person={p} />}{tab === "profile" && <Profile person={p} />}{tab === "leave" && <LeaveTab person={p} />}
          {tab === "goals" && <GoalsTab person={p} />}{tab === "documents" && <DocumentsTab person={p} />}{tab === "assets" && <AssetsTab person={p} />}
        </>
      )}</Load>
    </>
  );
}

function tenure(joined: string, tenant: string) {
  const days = daysBetween(joined, todayInIndia());
  const at = tenant.split(" ")[0];
  return days < 0 ? `Joins ${day(joined)}` : days < 60 ? `Joined ${day(joined)}` : days < 365 ? `${Math.floor(days / 30.44)} months at ${at}` : `${plural(Math.floor(days / 365.25) || 1, "year")} at ${at}`;
}

function Head({ person: p, onChanged }: { person: EmployeeDetail; onChanged: () => Promise<void> }) {
  const { me, can } = useSession();
  const router = useRouter();
  const [open, setOpen] = useState<"leave" | "invite" | "back">();
  const [invited, setInvited] = useState<Invited>();
  const edits = can("employee.write");
  const items: MenuItem[] = edits ? [
    ...(p.signIn === null && p.status !== "Exited" ? [{ label: "Invite to sign in", icon: "key" as const, onClick: () => setOpen("invite") }] : []),
    ...(p.status === "Probation" ? [{ label: "Confirm after probation", icon: "check" as const, onClick: () => setOpen("back") }] : []),
    ...(p.status === "Exited" ? [{ label: "Back at work", icon: "check" as const, onClick: () => setOpen("back") }] : []),
    ...(p.status !== "Exited" && p.employeeCode !== me.employeeCode ? [{ label: "Record that they’re leaving", icon: "warning" as const, risky: true, onClick: () => setOpen("leave") }] : []),
  ] : [];
  return (
    <header className="row between g20">
      <div className="line g20"><span className="wide-only"><Avatar name={p.fullName} size={88} /></span><span className="phone-only"><Avatar name={p.fullName} size={64} /></span>
        <div className="stack g6"><h1 className="person-name break">{p.fullName}</h1><span className="lead">{[p.designation, p.location].filter(Boolean).join(", ")}</span>
          <div className="row g8"><StatusTag status={p.status} /><Tag tone="grey">{p.employeeCode}</Tag>{p.exitDate ? <Tag tone="violet">Last day {fullDay(p.exitDate)}</Tag> : <Tag tone="violet">{tenure(p.joiningDate, me.tenant)}</Tag>}</div></div></div>
      <div className="row g10"><Button kind="second" icon="message" href={`mailto:${p.email}`}>Message</Button>{edits && <Button kind="second" icon="edit" onClick={() => router.push(`/people/${p.id}/edit`)}>Edit</Button>}<Menu label="More actions" items={items} /></div>
      {open === "leave" && <Leaving person={p} onClose={() => setOpen(undefined)} onSaved={onChanged} />}
      {open === "back" && <Confirm title={p.status === "Probation" ? `Confirm ${firstName(p.fullName)}?` : `Is ${firstName(p.fullName)} back at work?`} yes={p.status === "Probation" ? "Confirm" : "Mark as active"} busy="Saving" onClose={() => setOpen(undefined)} onYes={async () => { await api.post(`/employees/${p.id}/status`, { status: "Active" }); await onChanged(); }}>{p.status === "Probation" ? "Their status changes from probation to active." : "They join payroll again from this month, so check their salary before the next run."}</Confirm>}
      {open === "invite" && <Confirm title={`Invite ${firstName(p.fullName)} to sign in?`} yes="Create invitation" busy="Creating" onClose={() => setOpen(undefined)} onYes={async () => { setInvited((await api.post<{ link: Invited }>("/users/invite", { fullName: p.fullName, email: p.email, role: "Employee", employeeCode: p.employeeCode })).link); await onChanged(); }}>They can see their own payslips, leave and claims. They’ll sign in with {p.email}.</Confirm>}
      {invited && <InviteLink name={p.fullName} link={invited} onClose={() => setInvited(undefined)} />}
    </header>
  );
}

function Leaving({ person: p, onClose, onSaved }: { person: EmployeeDetail; onClose: () => void; onSaved: () => Promise<void> }) {
  const toast = useToast();
  const [status, setStatus] = useState<"OnNotice" | "Exited">(p.status === "OnNotice" ? "Exited" : "OnNotice");
  const [exitDate, setExit] = useState(p.exitDate ?? "");
  const save = useAction(async () => { await api.post(`/employees/${p.id}/status`, { status, exitDate: exitDate || null }); await onSaved(); onClose(); toast.saved(); });
  return (
    <FormModal title={`${firstName(p.fullName)} is leaving`} onClose={onClose} action={save} submit="Save" busy="Saving" fields={["exitDate", "status"]}>
      <RadioField label="Where are they now?" value={status} onChange={setStatus} options={[["OnNotice", "Serving notice"], ["Exited", "Already left"]]} />
      <DateField label="Last working day" value={exitDate} onChange={setExit} error={save.fields.exitDate} hint="Payroll pays up to and including this day" />
    </FormModal>
  );
}

function Profile({ person: p }: { person: EmployeeDetail }) {
  const { can } = useSession();
  const rows: [string, React.ReactNode][] = [
    ["Work email", <a key="m" href={`mailto:${p.email}`}>{p.email}</a>], ["Phone", p.phone ? <a key="p" href={`tel:${p.phone}`}>{p.phone}</a> : "Not added"], ["Department", p.department], ["Job title", p.designation], ["Location", p.location || "Not set"],
    ["Reports to", p.managerId ? <Link key="r" href={`/people/${p.managerId}`}>{p.managerName}</Link> : "Nobody"], ["First day", fullDay(p.joiningDate)], ["Type of work", EMPLOYMENT.find(([k]) => k === p.employmentType)?.[1] ?? p.employmentType],
    ...(can("employee.write") ? [["Sign-in", p.signIn === null ? "Not invited" : { Active: "Active", Invited: "Invited, not joined yet", Disabled: "No access" }[p.signIn] ?? p.signIn] as [string, string]] : []),
  ];
  return <dl className="pairs middle measure">{rows.map(([k, v]) => <div key={k}><dt className="muted">{k}</dt><dd>{v}</dd></div>)}</dl>;
}

function LeaveTab({ person: p }: { person: EmployeeDetail }) {
  const balance = useData<Balance[]>(`/leave/balance/${encodeURIComponent(p.employeeCode)}`);
  const leave = useData<Leave[]>("/leave");
  return (
    <Load from={balance} label="leave">{(rows) => (
      <>
        <div className="grid cols-3">{rows.filter((b) => b.quota > 0).map((b) => <div key={b.leaveType} className="panel" style={{ gap: 4, padding: 20 }}><span>{b.leaveType}</span><strong className="big" style={{ fontSize: 30 }}>{plural(b.balance, "day")}</strong><span className="small muted">of {b.quota}{b.waiting > 0 && `, ${b.waiting} waiting`}</span></div>)}</div>
        <section className="stack g8"><h2>Requests</h2>
          <Load from={leave} label="requests">{(all) => { const mine = all.filter((l) => l.employeeCode === p.employeeCode); return mine.length ? <ul className="lines">{mine.map((l) => <li key={l.id}><span className="stack grow-260"><strong>{l.leaveType} leave, {dayRange(l.from, l.to)}</strong><span className="muted">{plural(l.days, "day")}{l.reason && `. ${l.reason}`}</span></span><StatusTag status={l.status} /></li>)}</ul> : <State icon="calendar" title="No leave yet">Requests will show up here.</State>; }}</Load></section>
      </>
    )}</Load>
  );
}

function GoalsTab({ person: p }: { person: EmployeeDetail }) {
  const { can } = useSession();
  const goals = useData<Goal[]>(`/goals${query({ employeeCode: p.employeeCode })}`);
  return <Load from={goals} label="goals">{(rows) => rows.length ? <ul className="plain grid cols-wide">{rows.map((g) => <li key={g.id} className="panel"><strong className="item">{g.title}</strong>{g.description && <span className="muted">{g.description}</span>}<Progress percent={g.progress} label={`Due ${day(g.dueDate)}`} /></li>)}</ul>
    : <State icon="target" title="No goals yet" action={can("leave.approve") && <Button kind="second" size={44} href="/goals">Open goals</Button>}>Goals set for {firstName(p.fullName)} will show up here.</State>}</Load>;
}

function DocumentsTab({ person: p }: { person: EmployeeDetail }) {
  const documents = useData<PersonDocument[]>(`/documents${query({ employeeCode: p.employeeCode })}`);
  return <Load from={documents} label="documents">{(rows) => rows.length ? <Table label="Documents" rows={rows} rowKey={(d) => d.id} columns={[{ head: "Document", cell: (d) => <strong>{d.docType}</strong> }, { head: "Number", cell: (d) => d.maskedNumber || "Not given" }, { head: "Expires", cell: (d) => (d.expiresOn ? fullDay(d.expiresOn) : "Doesn’t") }, { head: "Status", cell: (d) => <StatusTag status={d.status} words={{ Pending: "To check" }} /> }]}
      phone={(d) => <><span className="stack"><strong>{d.docType}</strong><span className="small muted">{d.maskedNumber}</span></span><StatusTag status={d.status} words={{ Pending: "To check" }} /></>} />
    : <State icon="document" title="No documents yet" action={<Button kind="second" size={44} href="/documents">Open documents</Button>}>PAN, Aadhaar and other papers will show up here.</State>}</Load>;
}

function AssetsTab({ person: p }: { person: EmployeeDetail }) {
  const assets = useData<Asset[]>("/assets");
  return <Load from={assets} label="assets">{(all) => { const rows = all.filter((a) => a.assignedTo === p.employeeCode); return rows.length ? <ul className="lines">{rows.map((a) => <li key={a.id}><span className="chip teal"><Icon name="laptop" size={22} /></span><span className="stack grow"><strong>{a.name}</strong><span className="small muted">{a.assetTag}, {a.category}</span></span></li>)}</ul>
    : <State icon="laptop" title="Nothing assigned" action={<Button kind="second" size={44} href="/assets">Open assets</Button>}>Laptops, phones and cards given to {firstName(p.fullName)} will show up here.</State>; }}</Load>;
}
