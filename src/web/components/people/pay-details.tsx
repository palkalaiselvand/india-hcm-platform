"use client";
import { useState } from "react";
import { Button, IconButton } from "@/components/ui";
import { TextField } from "@/components/fields";
import { FormModal, Modal, useToast } from "@/components/overlays";
import { ApiError, api } from "@/lib/api";
import { useAction, wrong } from "@/lib/hooks";
import { firstName } from "@/lib/format";
import type { ChangeResult, PayDetails, Salary } from "@/lib/types";

type Field = "account" | "pan" | "uan" | "esi";
const NAMES: Record<Field, string> = { account: "account number", pan: "PAN", uan: "UAN", esi: "ESI number" };

/** Bank account, PAN, UAN and ESI. The full numbers stay on the server: showing one is a request with a reason, and is recorded. */
export function PayDetailsPanel({ details, salary, name, revealPath, savePath, canEdit, onChanged }: {
  details: PayDetails; salary?: Pick<Salary, "regime" | "state"> | null; name?: string; revealPath?: string; savePath: string; canEdit: boolean; onChanged: () => Promise<void>;
}) {
  const [showing, setShowing] = useState<Field>();
  const [editing, setEditing] = useState<"bank" | "numbers">();
  const row = (label: string, field: Field, ending: string, text = ending && `Ending ${ending}`) => (
    <div><dt className="muted">{label}</dt><dd className="line g10">{text || <span className="muted" style={{ fontWeight: 400 }}>Not added</span>}{ending && revealPath && <IconButton icon="eye" label={`Show ${NAMES[field]}`} right onClick={() => setShowing(field)} />}</dd></div>
  );
  return (
    <section className="stack g4">
      <div className="row between g12"><h2>Pay details</h2></div>
      <dl className="pairs middle">
        {row("Bank account", "account", details.accountEnding, details.accountEnding && `${details.bankName || "Bank"}, ending ${details.accountEnding}`)}
        {row("PAN", "pan", details.panEnding)}{row("UAN", "uan", details.uanEnding)}{details.esiEnding && row("ESI", "esi", details.esiEnding)}
        {salary && <><div><dt className="muted">Tax regime</dt><dd>{salary.regime}</dd></div><div><dt className="muted">Professional tax</dt><dd>{salary.state}</dd></div></>}
      </dl>
      {revealPath && <p className="small muted">Showing a full number is recorded in the audit log.</p>}
      {details.waiting ? <p className="small"><strong>Waiting for approval:</strong> {details.waiting.detail}</p>
        : canEdit && <div className="row g10" style={{ paddingTop: 8 }}><Button kind="second" size={44} onClick={() => setEditing("bank")}>{details.hasBankAccount ? "Change bank account" : "Add bank account"}</Button><Button kind="quiet" size={44} onClick={() => setEditing("numbers")}>PAN and UAN</Button></div>}
      {showing && revealPath && <Reveal field={showing} name={name ?? ""} path={revealPath} onClose={() => setShowing(undefined)} />}
      {editing && <EditPay kind={editing} details={details} name={name} path={savePath} onClose={() => setEditing(undefined)} onChanged={onChanged} />}
    </section>
  );
}

export function Reveal({ field, name, path, onClose, what }: { field?: Field; name: string; path: string; onClose: () => void; what?: string }) {
  const [reason, setReason] = useState("");
  const [value, setValue] = useState<string>();
  const show = useAction(async () => setValue((await api.post<{ value: string }>(path, { field, reason })).value));
  const label = what ?? NAMES[field!];
  if (value) {
    return <Modal title={`${firstName(name)}’s ${label}`} onClose={onClose}><p className="big break" style={{ fontSize: 28 }}>{value}</p><div className="row end g10"><Button onClick={onClose}>Done</Button></div></Modal>;
  }
  return (
    <FormModal title={`Show ${firstName(name)}’s ${label}?`} onClose={onClose} action={show} submit={`Show ${label}`} busy="Opening" fields={["reason"]}>
      <TextField label="Why do you need it?" value={reason} onChange={setReason} error={show.fields.reason} hint="Your name and this reason go in the audit log" maxLength={200} autoFocus />
    </FormModal>
  );
}

function EditPay({ kind, details, name, path, onClose, onChanged }: { kind: "bank" | "numbers"; details: PayDetails; name?: string; path: string; onClose: () => void; onChanged: () => Promise<void> }) {
  const toast = useToast();
  const [form, setForm] = useState({ bankName: details.bankName, ifsc: details.ifsc, accountNumber: "", again: "", pan: "", uan: "", esiNumber: "" });
  const set = (key: keyof typeof form) => (value: string) => setForm({ ...form, [key]: value });
  const save = useAction(async () => {
    if (kind === "bank" && form.accountNumber !== form.again) throw wrong({ again: "The two account numbers don’t match." });
    const clean = (v: string) => v.trim() || null;
    if (kind === "numbers" && !form.pan.trim() && !form.uan.trim() && !form.esiNumber.trim()) throw new ApiError("Enter at least one number.", 400);
    const result = await api.put<ChangeResult>(path, kind === "bank" ? { bankName: form.bankName, ifsc: form.ifsc, accountNumber: form.accountNumber } : { pan: clean(form.pan), uan: clean(form.uan), esiNumber: clean(form.esiNumber) });
    await onChanged(); onClose();
    if (result.applied) toast.saved("Pay details saved"); else toast.done("Sent for approval. The old details stay in use until then.");
  });
  const f = save.fields;
  const whose = name ? `${firstName(name)}’s ` : "your ";
  const known = (ending: string) => (ending ? `Now ending ${ending}. Leave empty to keep it.` : undefined);
  return kind === "bank" ? (
    <FormModal title={`${details.hasBankAccount ? "Change" : "Add"} ${whose}bank account`} onClose={onClose} action={save} submit="Save account" busy="Saving" fields={["bankName", "ifsc", "accountNumber", "again"]}>
      <TextField label="Bank" value={form.bankName} onChange={set("bankName")} error={f.bankName} placeholder="HDFC Bank" maxLength={80} />
      <TextField label="IFSC" value={form.ifsc} onChange={set("ifsc")} error={f.ifsc} placeholder="HDFC0001234" hint="On the cheque book or in the bank’s app" upper maxLength={11} />
      <TextField label="Account number" value={form.accountNumber} onChange={set("accountNumber")} error={f.accountNumber} inputMode="numeric" autoComplete="off" maxLength={24} />
      <TextField label="Account number again" value={form.again} onChange={set("again")} error={f.again} inputMode="numeric" autoComplete="off" maxLength={24} />
      {details.hasBankAccount && <p className="small muted">A second person checks a changed account before any salary goes to it.</p>}
    </FormModal>
  ) : (
    <FormModal title="PAN, UAN and ESI" onClose={onClose} action={save} submit="Save numbers" busy="Saving" fields={["pan", "uan", "esiNumber"]}>
      <TextField label="PAN" value={form.pan} onChange={set("pan")} error={f.pan} placeholder="ABCDE1234F" hint={known(details.panEnding) ?? "Without it, tax is deducted at a higher rate"} upper maxLength={12} />
      <TextField label="UAN" value={form.uan} onChange={set("uan")} error={f.uan} hint={known(details.uanEnding) ?? "12 digits, for provident fund"} inputMode="numeric" maxLength={14} />
      <TextField label="ESI number" value={form.esiNumber} onChange={set("esiNumber")} error={f.esiNumber} hint={known(details.esiEnding) ?? "Only if they are covered by ESI"} inputMode="numeric" maxLength={14} />
    </FormModal>
  );
}
