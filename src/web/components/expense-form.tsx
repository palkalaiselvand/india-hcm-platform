"use client";
import { useState } from "react";
import { Banner, Button } from "@/components/ui";
import { DateField, FormError, MoneyField, SelectField, TextField } from "@/components/fields";
import { FormModal } from "@/components/overlays";
import { api } from "@/lib/api";
import { useAction, wrong } from "@/lib/hooks";
import { toNumber, todayInIndia } from "@/lib/format";

export const CLAIM_TYPES = ["Travel", "Food", "Equipment", "Training", "Other"];
const FIELDS = ["amount", "expenseDate", "category", "description"];

function useClaim(onSent: () => void) {
  const [form, setForm] = useState({ amount: "", expenseDate: todayInIndia(), category: "Travel", description: "" });
  const set = (key: keyof typeof form) => (value: string) => setForm({ ...form, [key]: value });
  const send = useAction(async () => {
    const amount = toNumber(form.amount);
    if (!amount) throw wrong({ amount: "Enter the amount on the receipt." });
    await api.post("/me/expenses", { ...form, amount });
    onSent();
  });
  const f = send.fields;
  const fields = (
    <><MoneyField label="Amount" value={form.amount} onChange={set("amount")} error={f.amount} placeholder="640" />
      <div className="grid" style={{ gridTemplateColumns: "repeat(2, minmax(0, 1fr))", gap: 12 }}><DateField label="Date" value={form.expenseDate} max={todayInIndia()} onChange={set("expenseDate")} error={f.expenseDate} /><SelectField label="Type" value={form.category} options={CLAIM_TYPES} onChange={set("category")} error={f.category} /></div>
      <TextField label="What was it for?" value={form.description} onChange={set("description")} error={f.description} placeholder="Cab to client office" maxLength={200} />
      <Banner tone="info" title="Paid with your next salary">Once it’s approved. Keep the receipt: your approver may ask for it.</Banner></>
  );
  return { send, fields };
}

/** A page on a phone, a window on a computer. */
export function ClaimPage({ onSent }: { onSent: () => void }) {
  const { send, fields } = useClaim(onSent);
  return <form className="stack g20" onSubmit={send.submit} noValidate>{fields}<FormError action={send} fields={FIELDS} /><Button type="submit" size={56} full busy={send.busy}>{send.busy ? "Sending" : "Send claim"}</Button></form>;
}
export function ClaimModal({ onSent, onClose }: { onSent: () => void; onClose: () => void }) {
  const { send, fields } = useClaim(onSent);
  return <FormModal title="New claim" onClose={onClose} action={send} submit="Send claim" busy="Sending" fields={FIELDS}>{fields}</FormModal>;
}
