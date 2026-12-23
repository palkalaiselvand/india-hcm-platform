"use client";
import { useState } from "react";
import type { IconName } from "@/components/icon";
import { Icon } from "@/components/icon";
import { Avatar, Button, Load, NoAccess, Pages, State, type Tone } from "@/components/ui";
import { SelectField, TextField } from "@/components/fields";
import { useToast } from "@/components/overlays";
import { SettingsHead } from "@/components/settings-head";
import { useSession } from "@/lib/session";
import { api, query } from "@/lib/api";
import { useAction, useData, useDebounced } from "@/lib/hooks";
import { addDays, daysBetween, shortDay, time, todayInIndia } from "@/lib/format";

type Entry = { id: string; at: string; action: string; area: string; title: string; detail: string; actorName: string };
const LOOKS: [RegExp, IconName, Tone][] = [
  [/revealed$/, "eye", "check"], [/^auth\.(locked|recovered)/, "warning", "problem"], [/^(api-key|webhook|marketplace)/, "key", "info"], [/^tax/, "scales", "violet"], [/^payroll\.(approved|submitted|paid)/, "lock", "teal"],
  [/^(payroll|salary|expense|compliance|billing)/, "rupee", "teal"], [/^(auth|mfa|user|settings|paydetails)/, "shield", "info"], [/^(leave|attendance|holiday|shift)/, "calendar", "teal"], [/^asset/, "laptop", "grey"], [/^document/, "document", "grey"],
];
const look = (action: string): [IconName, Tone] => { const found = LOOKS.find(([pattern]) => pattern.test(action)); return found ? [found[1], found[2]] : ["person", "teal"]; };
const SIZE = 30;

export default function AuditLog() {
  const { can } = useSession();
  return can("audit.read") ? <Log /> : <><SettingsHead /><NoAccess /></>;
}

function Log() {
  const toast = useToast();
  const [search, setSearch] = useState("");
  const [area, setArea] = useState("");
  const [when, setWhen] = useState("90");
  const [page, setPage] = useState(1);
  const words = useDebounced(search);
  const today = todayInIndia();
  const since = when === "all" ? undefined : `${when === "year" ? `${today.slice(0, 4)}-01-01` : addDays(today, -Number(when))}T00:00:00+05:30`;
  const entries = useData<{ items: Entry[]; total: number }>(`/audit${query({ search: words, area, since, page, pageSize: SIZE })}`);
  const save = useAction(async () => { try { await api.download("/reports/audit.csv", "audit-log.csv"); toast.saved("Audit log downloaded"); } catch (e) { toast.failed((e as Error).message); } });
  const change = (set: (v: string) => void) => (value: string) => { set(value); setPage(1); };
  return (
    <>
      <SettingsHead><Button kind="second" icon="download" busy={save.busy} onClick={() => void save.run()}>Export</Button></SettingsHead>
      <div className="row g12 filters"><div style={{ flex: "1 1 260px", minWidth: 0 }}><TextField label="Search" type="search" icon="search" placeholder="Person or action" value={search} onChange={change(setSearch)} /></div>
        <div style={{ flex: "0 1 190px", minWidth: 150 }}><SelectField label="Area" value={area} onChange={change(setArea)} options={[["", "Everything"], ["Payroll", "Payroll"], ["People", "People"], ["Security", "Security"], ["Workspace", "Workspace"]]} /></div><div style={{ flex: "0 1 190px", minWidth: 150 }}><SelectField label="When" value={when} onChange={change(setWhen)} options={[["90", "Last 3 months"], ["7", "Last 7 days"], ["year", "This year"], ["all", "Any time"]]} /></div></div>
      <Load from={entries} label="the audit log">{(data) => data.items.length ? <><ul className="lines">{data.items.map((e) => { const [icon, tone] = look(e.action); return (
        <li key={e.id}><span className={`square ${tone}`}><Icon name={icon} size={22} /></span><div className="stack grow-260"><strong className="break">{e.title}</strong>{e.detail && <span className="muted break">{e.detail}</span>}</div>{e.actorName && <span className="line g8"><Avatar name={e.actorName} size={32} />{e.actorName}</span>}<span className="muted" style={{ minWidth: 130, textAlign: "right" }}>{moment(e.at)}</span></li>); })}</ul>
        <Pages page={page} size={SIZE} total={data.total} onChange={setPage} noun="entries" /></> : <State icon="search" tone="info" title="Nothing matches" action={<Button kind="second" size={44} onClick={() => { setSearch(""); setArea(""); setWhen("all"); setPage(1); }}>Show everything</Button>}>Try fewer words, or a longer time.</State>}</Load>
    </>
  );
}
function moment(at: string) {
  const days = daysBetween(todayInIndia(new Date(at)), todayInIndia());
  return `${days === 0 ? "Today" : days === 1 ? "Yesterday" : shortDay(at)}, ${time(at)}`;
}
