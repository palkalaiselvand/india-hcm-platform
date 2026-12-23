"use client";
import { useState } from "react";
import { Avatar, Banner, Button, Load, PageHead, State, Switcher, Table, Tag } from "@/components/ui";
import { PersonField, SelectField, TextField, type PersonOption } from "@/components/fields";
import { Confirm, FormModal, useToast } from "@/components/overlays";
import { useSession } from "@/lib/session";
import { api } from "@/lib/api";
import { useAction, useData, wrong } from "@/lib/hooks";
import { day, firstName, plural } from "@/lib/format";
import type { Asset } from "@/lib/types";

export default function Assets() {
  const { can } = useSession();
  return can("employee.read") ? <Everything /> : <Mine />;
}

function Mine() {
  const assets = useData<Asset[]>("/me/assets");
  return <><PageHead title="My stuff" lead="What the company has given you. Hand it back if you leave." /><Load from={assets} label="your things">{(rows) => rows.length ? <ul className="lines">{rows.map((a) => <li key={a.id}><div className="stack grow-260"><strong className="item">{a.name}</strong><span className="muted">{a.category}, {a.assetTag}</span></div></li>)}</ul> : <State icon="laptop" title="Nothing yet">Laptops and phones given to you will show up here.</State>}</Load></>;
}

function Everything() {
  const { can } = useSession();
  const toast = useToast();
  const edits = can("employee.write");
  const assets = useData<Asset[]>("/assets");
  const [search, setSearch] = useState("");
  const [status, setStatus] = useState<"all" | "Assigned" | "Available">("all");
  const [adding, setAdding] = useState(false);
  const [giving, setGiving] = useState<Asset>();
  const [returning, setReturning] = useState<Asset>();
  const all = assets.data ?? [];
  const free = all.filter((a) => a.status !== "Assigned").length;
  const due = all.filter((a) => a.holderLeft);
  const leaver = due[0];
  const theirs = due.filter((a) => a.assignedTo === leaver?.assignedTo).length;
  const words = search.trim().toLowerCase();
  const rows = all.filter((a) => (status === "all" || a.status === status) && (!words || [a.name, a.assetTag, a.category, a.assignedName ?? ""].some((v) => v.toLowerCase().includes(words))));
  const tag = (a: Asset) => (a.holderLeft ? <Tag tone="check">Return due</Tag> : a.status === "Assigned" ? <Tag tone="teal">Assigned</Tag> : <Tag tone="good">Free</Tag>);
  const act = (a: Asset) => edits && (a.status === "Assigned" ? <Button kind="second" size={44} label={`Return ${a.name}, ${a.assetTag}`} onClick={() => setReturning(a)}>Return</Button> : <Button size={44} label={`Assign ${a.name}, ${a.assetTag}`} onClick={() => setGiving(a)}>Assign</Button>);
  return (
    <>
      <PageHead title="Assets" lead={assets.data && `${plural(all.length, "item")}, ${free} free to assign.`}>{edits && <Button icon="plus" onClick={() => setAdding(true)}>Add asset</Button>}</PageHead>
      {leaver && <Banner tone="check" title={`${leaver.assignedName} still has ${plural(theirs, "item")}`} action={edits && leaver.holderEmail && <Button kind="second" size={44} href={`mailto:${leaver.holderEmail}?subject=${encodeURIComponent("Please return your equipment")}`}>Email {firstName(leaver.assignedName!)}</Button>}>They left{leaver.holderLeftOn && ` on ${day(leaver.holderLeftOn)}`}. Collect {theirs === 1 ? "it" : "them"} before the final settlement.</Banner>}
      <Load from={assets} label="assets">{() => all.length ? <>
        <div className="row g12 filters"><div style={{ flex: "1 1 280px" }}><TextField label="Search" type="search" icon="search" placeholder="Tag, name or person" value={search} onChange={setSearch} /></div><Switcher label="Asset status" value={status} onChange={setStatus} options={[["all", "All"], ["Assigned", "Assigned"], ["Available", "Free"]]} /></div>
        {rows.length ? <Table label="Assets" rows={rows} rowKey={(a) => a.id} columns={[
          { head: "Item", width: "30%", cell: (a) => <><strong>{a.name}</strong><div className="small muted">{a.category}</div></> }, { head: "Tag", cell: (a) => a.assetTag },
          { head: "With", width: "26%", cell: (a) => a.assignedName && <div className="line g12"><Avatar name={a.assignedName} size={36} /><span className="stack"><strong>{a.assignedName}</strong><span className="small muted">{a.holderLeft && a.holderLeftOn ? `Left ${day(a.holderLeftOn)}` : a.assignedTo}</span></span></div> }, { head: "Status", cell: tag }, { head: "Actions", hideHead: true, right: true, cell: act },
        ]} phone={(a) => <><span className="stack grow"><strong>{a.name}</strong><span className="small muted">{a.assetTag}{a.assignedName && `, with ${a.assignedName}`}</span></span><span className="line g8">{tag(a)}{act(a)}</span></>} /> : <State icon="search" tone="info" title="Nothing matches" action={<Button kind="second" size={44} onClick={() => { setSearch(""); setStatus("all"); }}>Clear search</Button>}>Try a tag, a name or a person.</State>}</>
        : <State icon="laptop" title="No assets yet" action={edits && <Button size={44} onClick={() => setAdding(true)}>Add asset</Button>}>Add laptops, phones and cards to know who has what.</State>}</Load>
      {adding && <Add onClose={() => setAdding(false)} onSaved={assets.reload} />}
      {giving && <Give asset={giving} onClose={() => setGiving(undefined)} onSaved={assets.reload} />}
      {returning && <Confirm title={`Take back ${returning.name}?`} yes="Mark as returned" busy="Saving" onClose={() => setReturning(undefined)} onYes={async () => { await api.post(`/assets/${returning.id}/assign`, { employeeCode: null }); await assets.reload(); toast.done(`${returning.name} returned`, () => api.post(`/assets/${returning.id}/assign`, { employeeCode: returning.assignedTo }).then(assets.reload)); }}>{returning.assetTag} is with {returning.assignedName}. It will be free to give to someone else.</Confirm>}
    </>
  );
}

function Add({ onClose, onSaved }: { onClose: () => void; onSaved: () => Promise<void> }) {
  const toast = useToast();
  const [form, setForm] = useState({ name: "", category: "Laptop", assetTag: "" });
  const save = useAction(async () => { await api.post("/assets", form); await onSaved(); toast.done(`${form.name.trim()} added`); onClose(); });
  const f = save.fields;
  return <FormModal title="Add asset" onClose={onClose} action={save} submit="Add asset" busy="Adding" fields={Object.keys(form)}><TextField label="What is it?" value={form.name} onChange={(name) => setForm({ ...form, name })} error={f.name} placeholder="ThinkPad T14" maxLength={120} autoFocus /><SelectField label="Type" value={form.category} onChange={(category) => setForm({ ...form, category })} options={["Laptop", "Monitor", "Phone", "Access card", "Other"]} error={f.category} /><TextField label="Tag" value={form.assetTag} onChange={(assetTag) => setForm({ ...form, assetTag })} error={f.assetTag} hint="The number on its sticker" maxLength={40} /></FormModal>;
}
function Give({ asset, onClose, onSaved }: { asset: Asset; onClose: () => void; onSaved: () => Promise<void> }) {
  const toast = useToast();
  const [person, setPerson] = useState<PersonOption | null>(null);
  const save = useAction(async () => { if (!person) throw wrong({ employeeCode: "Choose a person." }); await api.post(`/assets/${asset.id}/assign`, { employeeCode: person.employeeCode }); await onSaved(); toast.done(`${asset.name} is with ${firstName(person.fullName)}`, () => api.post(`/assets/${asset.id}/assign`, { employeeCode: null }).then(onSaved)); onClose(); });
  return <FormModal title={`Assign ${asset.name}`} onClose={onClose} action={save} submit="Assign" busy="Assigning" fields={["employeeCode"]}><PersonField label="Give it to" value={person} onChange={setPerson} error={save.fields.employeeCode} hint={asset.assetTag} /></FormModal>;
}
