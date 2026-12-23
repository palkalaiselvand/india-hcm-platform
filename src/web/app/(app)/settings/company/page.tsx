"use client";
import { useState } from "react";
import { Button, Load, NoAccess } from "@/components/ui";
import { FormError, SelectField, TextField } from "@/components/fields";
import { FormModal, useToast } from "@/components/overlays";
import { SettingsHead } from "@/components/settings-head";
import { useSession } from "@/lib/session";
import { api } from "@/lib/api";
import { useAction, useData } from "@/lib/hooks";
import type { Settings } from "@/lib/types";

const COLOURS: [string, string][] = [["Peacock", "#0f766e"], ["Indigo", "#3a4fa3"], ["Rani", "#a8215c"], ["Slate", "#3f4f5c"]];
const FIELDS = ["companyName", "legalName", "pan", "tan", "gstin", "pfCode", "esiCode", "payday", "attendanceLockDay", "weekend", "brandColour"] as const;
const nth = (n: number) => `${n}${n % 10 === 1 && n !== 11 ? "st" : n % 10 === 2 && n !== 12 ? "nd" : n % 10 === 3 && n !== 13 ? "rd" : "th"}`;
const days = (standard: number[], current: number, first?: [string, string]): [string, string][] => [...(first ? [first] : []), ...[...new Set([...standard, current])].filter((n) => !first || n > 0).sort((a, b) => a - b).map((n): [string, string] => [String(n), n === 1 ? "First day of the month" : `${nth(n)} of the month`])];

export default function Company() {
  const { can } = useSession();
  const settings = useData<Settings>(can("tenant.admin") ? "/settings" : null);
  return <><SettingsHead />{can("tenant.admin") ? <Load from={settings} label="company settings">{(s) => <Form key={JSON.stringify(s)} s={s} onSaved={settings.set} />}</Load> : <NoAccess />}</>;
}

function Form({ s, onSaved }: { s: Settings; onSaved: (s: Settings) => void }) {
  const { refresh } = useSession();
  const toast = useToast();
  const start = Object.fromEntries(FIELDS.map((k) => [k, String(s[k] ?? "")])) as Record<(typeof FIELDS)[number], string>;
  const [form, setForm] = useState(start);
  const [bank, setBank] = useState(false);
  const set = (key: keyof typeof form) => (value: string) => setForm({ ...form, [key]: value });
  const save = useAction(async () => { const next = await api.put<Settings>("/settings", { ...form, payday: Number(form.payday), attendanceLockDay: Number(form.attendanceLockDay) }); toast.saved("Changes saved"); await refresh(); onSaved(next); });
  const f = save.fields;
  const changed = FIELDS.some((k) => form[k] !== start[k]);
  return (
    <form className="stack g36" onSubmit={save.submit} noValidate>
      <section className="stack g20"><h2>Company details</h2><div className="grid cols-2" style={{ gap: 20 }}>
        <TextField label="Company name" value={form.companyName} onChange={set("companyName")} error={f.companyName} maxLength={120} autoComplete="organization" /><TextField label="Legal name" value={form.legalName} onChange={set("legalName")} error={f.legalName} hint="As registered, if it’s different" maxLength={200} />
        <TextField label="PAN" value={form.pan} onChange={set("pan")} error={f.pan} hint="Used on Form 130 and Form 138" upper maxLength={10} /><TextField label="TAN" value={form.tan} onChange={set("tan")} error={f.tan} hint="Used to pay TDS" upper maxLength={10} /><TextField label="GSTIN" value={form.gstin} onChange={set("gstin")} error={f.gstin} hint="For GST on your invoices" upper maxLength={15} />
        <TextField label="PF establishment code" value={form.pfCode} onChange={set("pfCode")} error={f.pfCode} maxLength={30} /><TextField label="ESI employer code" value={form.esiCode} onChange={set("esiCode")} error={f.esiCode} maxLength={30} /></div></section>
      <section className="stack g20"><h2>Payroll calendar</h2><div className="grid cols-2" style={{ gap: 20 }}>
        <SelectField label="Payday" value={form.payday} onChange={set("payday")} error={f.payday} options={days([1, 5, 7, 10, 25, 28], s.payday, ["0", "Last day of the month"])} /><SelectField label="Attendance locks" value={form.attendanceLockDay} onChange={set("attendanceLockDay")} error={f.attendanceLockDay} options={days([18, 20, 22, 25, 28], s.attendanceLockDay)} /><SelectField label="Weekends" value={form.weekend} onChange={set("weekend")} error={f.weekend} options={[["SaturdayAndSunday", "Saturday and Sunday"], ["SundayOnly", "Sunday only"]]} /></div></section>
      <section className="stack g16"><h2>Account that pays salaries</h2><div className="lines"><div className="line-item"><div className="stack grow-260"><strong className="item">{s.debitAccountEnding ? `Account ending ${s.debitAccountEnding}` : "No account yet"}</strong><span className="muted">{s.debitAccountEnding ? s.debitIfsc : "The bank file needs it."}</span></div><Button kind="second" size={44} onClick={() => setBank(true)}>{s.debitAccountEnding ? "Change account" : "Add account"}</Button></div></div></section>
      <fieldset className="stack g16"><legend className="h2">Brand colour</legend><p className="muted">Used for buttons and highlights in your workspace.</p><div className="row g12">{COLOURS.map(([name, colour]) => <label key={name} className="swatch"><input type="radio" name="brand" checked={form.brandColour === name} onChange={() => set("brandColour")(name)} /><span style={{ background: colour }} />{name}</label>)}</div></fieldset>
      <FormError action={save} fields={[...FIELDS]} />
      <div className="row g10"><Button type="submit" busy={save.busy} disabled={!changed}>{save.busy ? "Saving" : "Save changes"}</Button><Button kind="quiet" disabled={!changed} onClick={() => { setForm(start); save.clear(); }}>Discard</Button></div>
      {bank && <Bank onClose={() => setBank(false)} onSaved={onSaved} />}
    </form>
  );
}

function Bank({ onClose, onSaved }: { onClose: () => void; onSaved: (s: Settings) => void }) {
  const toast = useToast();
  const [form, setForm] = useState({ debitAccountNumber: "", debitIfsc: "" });
  const save = useAction(async () => { const next = await api.put<Settings>("/settings", form); toast.done("Account saved"); onClose(); onSaved(next); });
  return <FormModal title="Account that pays salaries" onClose={onClose} action={save} submit="Save account" busy="Saving" fields={["debitAccountNumber", "debitIfsc"]}><p>We encrypt the number and show only the last four digits.</p><TextField label="Account number" value={form.debitAccountNumber} onChange={(debitAccountNumber) => setForm({ ...form, debitAccountNumber })} error={save.fields.debitAccountNumber} inputMode="numeric" maxLength={18} autoComplete="off" /><TextField label="IFSC" value={form.debitIfsc} onChange={(debitIfsc) => setForm({ ...form, debitIfsc })} error={save.fields.debitIfsc} upper maxLength={11} placeholder="HDFC0001234" /></FormModal>;
}
