"use client";
import { useState } from "react";
import { Button, Load, PageHead, Person, State, StatusTag, Switcher, Table, Tag } from "@/components/ui";
import { DateField, PersonField, SelectField, TextField, type PersonOption } from "@/components/fields";
import { FormModal, Modal, useToast } from "@/components/overlays";
import { Reveal } from "@/components/people/pay-details";
import { useSession } from "@/lib/session";
import { api } from "@/lib/api";
import { useAction, useData, wrong } from "@/lib/hooks";
import { daysBetween, firstName, fullDay, plural, todayInIndia } from "@/lib/format";
import { papersToAdd } from "@/lib/documents";
import type { PayDetails, PersonDocument } from "@/lib/types";

const TYPES = ["PAN", "Aadhaar", "Passport", "Driving licence", "Voter ID", "Bank proof", "Degree", "Offer letter", "Other"];
type Row = PersonDocument & { missing?: boolean };
const expiresSoon = (d: Row) => !!d.expiresOn && daysBetween(todayInIndia(), d.expiresOn) <= 60;
const ending = (d: Row) => (d.missing ? "" : d.maskedNumber ? `Ending ${d.maskedNumber.slice(-4)}` : "Not given");
function status(d: Row) {
  if (d.missing) return <Tag tone="problem">Missing</Tag>;
  if (d.status !== "Rejected" && expiresSoon(d)) { const left = daysBetween(todayInIndia(), d.expiresOn!); return <Tag tone={left < 0 ? "problem" : "check"}>{left < 0 ? "Expired" : `Expires in ${plural(left, "day")}`}</Tag>; }
  return <StatusTag status={d.status} words={{ Rejected: "Not accepted" }} />;
}

export default function Documents() {
  const { can } = useSession();
  return can("employee.write", "paydetails.manage") ? <Everyone /> : <Mine />;
}

function Mine() {
  const { me } = useSession();
  const mine = useData<Row[]>(me.employeeCode ? "/me/documents" : null);
  const pay = useData<PayDetails>(me.employeeCode ? "/me/pay-details" : null);
  const [adding, setAdding] = useState<string>();
  if (!me.employeeCode) return <><PageHead title="Documents" /><State icon="document" tone="info" title="Your sign-in isn’t linked to an employee record">Documents belong to a person’s record. Ask HR to link yours.</State></>;
  const needed = mine.data && pay.data ? papersToAdd(mine.data, pay.data) : [];
  return (
    <>
      <PageHead title="Documents" lead="Numbers are encrypted. HR sees only the last digits unless they give a reason."><Button icon="plus" onClick={() => setAdding(needed[0] ?? "PAN")}>Add a document</Button></PageHead>
      <Load from={mine} label="your documents">{(rows) => needed.length + rows.length === 0 ? <State icon="document" tone="good" title="Nothing to add">Payroll has your PAN. Add another document if HR asks for one.</State> : <ul className="lines">{needed.map((t) => <li key={t}><div className="stack grow-260"><strong className="item">{t}</strong><span className="muted">Without it, more tax is deducted.</span></div><Tag tone="problem">Missing</Tag><Button size={44} label={`Add your ${t}`} onClick={() => setAdding(t)}>Add</Button></li>)}
        {rows.map((d) => <li key={d.id}><div className="stack grow-260"><strong className="item">{d.docType}</strong><span className="muted">{ending(d)}{d.expiresOn && `, expires ${fullDay(d.expiresOn)}`}</span></div>{status(d)}{d.status === "Rejected" && <Button size={44} label={`Add your ${d.docType} again`} onClick={() => setAdding(d.docType)}>Add again</Button>}</li>)}</ul>}</Load>
      {adding && <AddDocument type={adding} mine onClose={() => setAdding(undefined)} onSaved={mine.reload} />}
    </>
  );
}

function Everyone() {
  const { can } = useSession();
  const toast = useToast();
  const edits = can("employee.write");
  const documents = useData<Row[]>("/documents");
  const missing = useData<{ employeeCode: string; employeeName: string; docType: string }[]>("/documents/missing");
  const [view, setView] = useState<"all" | "check" | "missing" | "expiring">("all");
  const [asking, setAsking] = useState<{ person: PersonOption | null; about: string }>();
  const [adding, setAdding] = useState(false);
  const [checking, setChecking] = useState<Row>();
  const [reveal, setReveal] = useState<Row>();
  const [reminded, setReminded] = useState<string[]>([]);
  const gaps: Row[] = (missing.data ?? []).map((m) => ({ ...m, id: `${m.employeeCode}:${m.docType}`, maskedNumber: "", fileName: "", status: "Missing", expiresOn: null, canReveal: false, missing: true }));
  const pending = (documents.data ?? []).filter((d) => d.status === "PendingVerification");
  const expiring = (documents.data ?? []).filter((d) => d.status !== "Rejected" && expiresSoon(d));
  const rest = (documents.data ?? []).filter((d) => !pending.includes(d));
  const rows = { all: [...pending, ...gaps, ...rest], check: pending, missing: gaps, expiring }[view];
  const remind = async (d: Row) => { try { await api.post("/documents/remind", { employeeCode: d.employeeCode, about: d.docType }); setReminded((all) => [...all, d.id]); toast.done(`${firstName(d.employeeName)} has been reminded`); } catch (e) { toast.failed((e as Error).message); } };
  const act = (d: Row) => {
    if (d.missing || (expiresSoon(d) && d.status === "Verified")) return reminded.includes(d.id) ? <span className="muted">Reminded</span> : <Button kind="second" size={44} label={`Ask ${d.employeeName} for ${d.missing ? "their" : "a new"} ${d.docType}`} onClick={() => void remind(d)}>{d.missing ? "Remind" : "Ask for new"}</Button>;
    if (d.status === "PendingVerification" && edits) return <Button size={44} label={`Check ${d.employeeName}’s ${d.docType}`} onClick={() => setChecking(d)}>Check</Button>;
    return d.canReveal && can("paydetails.manage") && <Button kind="quiet" size={44} label={`Show ${d.employeeName}’s ${d.docType} number`} onClick={() => setReveal(d)}>Show number</Button>;
  };
  return (
    <>
      <PageHead title={!documents.data ? "Documents" : pending.length ? `${plural(pending.length, "document")} to check` : gaps.length ? `${plural(gaps.length, "document is", "documents are")} missing` : "Every document is checked"} lead="Numbers are encrypted. Only people with permission can reveal them."><Button kind={edits ? "second" : "main"} icon="message" onClick={() => setAsking({ person: null, about: "PAN" })}>Request a document</Button>{edits && <Button icon="plus" onClick={() => setAdding(true)}>Add a document</Button>}</PageHead>
      <Switcher label="Document views" value={view} onChange={setView} options={[["all", "All"], ["check", "To check"], ["missing", "Missing"], ["expiring", "Expiring"]]} />
      <Load from={documents} label="documents">{() => rows.length ? <Table label="Documents" rows={rows} rowKey={(d) => d.id} columns={[
        { head: "Person", width: "28%", cell: (d) => <Person name={d.employeeName} detail={d.employeeCode} /> }, { head: "Document", cell: (d) => <strong>{d.docType}</strong> }, { head: "Number", cell: ending }, { head: "Status", cell: status }, { head: "Actions", hideHead: true, right: true, width: "22%", cell: act },
      ]} phone={(d) => <><span className="stack grow"><strong>{d.employeeName}</strong><span className="small muted">{[d.docType, ending(d)].filter(Boolean).join(", ")}</span></span><span className="line g8">{status(d)}{act(d)}</span></>} />
        : <State icon="document" tone="good" title={{ all: "No documents yet", check: "Nothing to check", missing: "Nothing is missing", expiring: "Nothing expires soon" }[view]}>{view === "all" ? "Ask people for the ones payroll needs." : "Come back when there’s news. We’ll show it here."}</State>}</Load>
      <p className="muted">India HCM keeps the numbers, not the files. Check the paper or scan itself before you accept a number.</p>
      {asking && <Request start={asking} onClose={() => setAsking(undefined)} />}
      {adding && <AddDocument type="PAN" onClose={() => setAdding(false)} onSaved={documents.reload} />}
      {checking && <Check d={checking} onClose={() => setChecking(undefined)} onSaved={async () => { await Promise.all([documents.reload(), missing.reload()]); }} onReveal={checking.canReveal && can("paydetails.manage") ? () => { setReveal(checking); setChecking(undefined); } : undefined} />}
      {reveal && <Reveal name={reveal.employeeName} what={`${reveal.docType} number`} path={`/documents/${reveal.id}/reveal`} onClose={() => setReveal(undefined)} />}
    </>
  );
}

function Check({ d, onClose, onSaved, onReveal }: { d: Row; onClose: () => void; onSaved: () => Promise<void>; onReveal?: () => void }) {
  const toast = useToast();
  const [busy, setBusy] = useState("");
  const decide = async (decision: string) => { setBusy(decision); try { await api.post(`/documents/${d.id}/decision`, { decision }); await onSaved(); toast.done(decision === "Verified" ? `${d.docType} checked` : `${d.docType} not accepted`); onClose(); } catch (e) { toast.failed((e as Error).message); setBusy(""); } };
  return (
    <Modal title={`${firstName(d.employeeName)}’s ${d.docType}`} onClose={onClose}><dl className="pairs">{([["Number", ending(d)], ["File", d.fileName || "Not named"], ["Expires", d.expiresOn ? fullDay(d.expiresOn) : "No date"]] as [string, string][]).map(([k, v]) => <div key={k}><dt className="muted">{k}</dt><dd>{v}</dd></div>)}</dl>
      {onReveal && <Button kind="quiet" size={44} icon="eye" onClick={onReveal}>Show the full number</Button>}<p className="muted">Compare it with the document itself.{d.docType === "PAN" && " A checked PAN is the one payroll uses."}</p>
      <div className="row end g10"><Button kind="risky" busy={busy === "Rejected"} onClick={() => void decide("Rejected")}>Don’t accept</Button><Button busy={busy === "Verified"} onClick={() => void decide("Verified")}>It matches</Button></div></Modal>
  );
}

function Request({ start, onClose }: { start: { person: PersonOption | null; about: string }; onClose: () => void }) {
  const toast = useToast();
  const [person, setPerson] = useState(start.person);
  const [about, setAbout] = useState(start.about);
  const send = useAction(async () => { if (!person) throw wrong({ employeeCode: "Choose a person." }); await api.post("/documents/remind", { employeeCode: person.employeeCode, about }); toast.done(`${firstName(person.fullName)} has been asked`); onClose(); });
  return <FormModal title="Request a document" onClose={onClose} action={send} submit="Send request" busy="Sending" fields={["employeeCode", "about"]}><PersonField label="Person" value={person} onChange={setPerson} error={send.fields.employeeCode} /><SelectField label="Document" value={about} onChange={setAbout} options={TYPES} error={send.fields.about} /></FormModal>;
}

function AddDocument({ type, mine, onClose, onSaved }: { type: string; mine?: boolean; onClose: () => void; onSaved: () => Promise<void> }) {
  const toast = useToast();
  const [person, setPerson] = useState<PersonOption | null>(null);
  const [form, setForm] = useState({ docType: type, number: "", expiresOn: "" });
  const save = useAction(async () => {
    if (!mine && !person) throw wrong({ employeeCode: "Choose a person." });
    await api.post(mine ? "/me/documents" : "/documents", { ...form, employeeCode: person?.employeeCode, expiresOn: form.expiresOn || null }); await onSaved(); toast.done(mine ? `${form.docType} sent to HR` : `${form.docType} added`); onClose();
  });
  const f = save.fields;
  const expires = ["Passport", "Driving licence"].includes(form.docType);
  return <FormModal title="Add a document" onClose={onClose} action={save} submit="Save document" busy="Saving" fields={["employeeCode", "docType", "number", "expiresOn"]}>{!mine && <PersonField label="Person" value={person} onChange={setPerson} error={f.employeeCode} />}<SelectField label="Document" value={form.docType} onChange={(docType) => setForm({ ...form, docType })} options={TYPES} error={f.docType} />
    <TextField label="Number" value={form.number} onChange={(number) => setForm({ ...form, number })} error={f.number} upper maxLength={30} autoComplete="off" placeholder={form.docType === "PAN" ? "ABCDE1234F" : undefined} hint={form.docType === "Aadhaar" ? "We keep only the last four digits" : "We encrypt it"} />{expires && <DateField label="Expires on" value={form.expiresOn} onChange={(expiresOn) => setForm({ ...form, expiresOn })} error={f.expiresOn} />}</FormModal>;
}
