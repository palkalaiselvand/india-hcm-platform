"use client";
import { useState } from "react";
import { Banner, Button, Load, PageHead, State, Table, Tag } from "@/components/ui";
import { TextField, Tick } from "@/components/fields";
import { Confirm, FormModal, useToast } from "@/components/overlays";
import { api } from "@/lib/api";
import { useAction, useData } from "@/lib/hooks";
import { ago } from "@/lib/format";

type Key = { id: string; name: string; prefix: string; scopes: string[]; createdAt: string; lastUsedAt: string | null; revoked: boolean };
type Hook = { id: string; url: string; events: string[]; active: boolean };
const EVENTS: Record<string, string> = { "employee.created": "Person added", "leave.approved": "Leave approved", "payroll.approved": "Payroll approved", "payroll.paid": "Payroll paid" };
const reads = (scopes: string[]) => scopes.map((s) => (s === "employee.read" ? "Employees" : s)).join(", ");

export default function Developer() {
  const toast = useToast();
  const keys = useData<Key[]>("/marketplace/api-keys");
  const hooks = useData<Hook[]>("/marketplace/webhooks");
  const [open, setOpen] = useState<"key" | "hook">();
  const [secret, setSecret] = useState<{ title: string; value: string; copy: string }>();
  const [off, setOff] = useState<Key>();
  const [gone, setGone] = useState<Hook>();
  const live = (keys.data ?? []).filter((k) => !k.revoked);
  const active = (hooks.data ?? []).filter((h) => h.active);
  const revoke = (k: Key) => <Button kind="risky" size={44} label={`Revoke ${k.name}`} onClick={() => setOff(k)}>Revoke</Button>;
  const remove = (h: Hook) => <Button kind="risky" size={44} label={`Remove ${h.url}`} onClick={() => setGone(h)}>Remove</Button>;
  return (
    <>
      <PageHead title="API keys and webhooks" lead="For your developers." back={["/integrations", "Integrations"]}><Button icon="plus" onClick={() => setOpen("key")}>Create key</Button></PageHead>
      {secret && <Secret {...secret} onDone={() => setSecret(undefined)} />}
      <section className="stack g8"><h2>Keys</h2><Load from={keys} label="keys">{() => live.length ? <Table label="API keys" rows={live} rowKey={(k) => k.id} columns={[
        { head: "Name", width: "28%", cell: (k) => <strong>{k.name}</strong> }, { head: "Starts with", cell: (k) => k.prefix }, { head: "Can read", cell: (k) => reads(k.scopes) }, { head: "Last used", cell: (k) => (k.lastUsedAt ? ago(k.lastUsedAt) : "Never") }, { head: "Actions", hideHead: true, right: true, cell: revoke },
      ]} phone={(k) => <><span className="stack grow"><strong>{k.name}</strong><span className="small muted">{k.prefix}, {k.lastUsedAt ? `used ${ago(k.lastUsedAt).toLowerCase()}` : "never used"}</span></span>{revoke(k)}</>} />
        : <State icon="key" title="No keys yet" action={<Button size={44} onClick={() => setOpen("key")}>Create key</Button>}>A key lets another system read your people. Send it in the X-Api-Key header.</State>}</Load></section>
      <section className="stack g16"><div className="row between g12"><h2>Webhooks</h2><Button kind="second" size={44} icon="plus" onClick={() => setOpen("hook")}>Add webhook</Button></div>
        <Banner tone="info" title="We don’t send these yet">You can save an address now. Nothing is delivered until sending is ready.</Banner>
        <Load from={hooks} label="webhooks">{() => active.length ? <Table label="Webhooks" rows={active} rowKey={(h) => h.id} columns={[
          { head: "Sends to", width: "40%", cell: (h) => <strong className="break">{h.url}</strong> }, { head: "When", width: "26%", cell: (h) => h.events.map((e) => EVENTS[e] ?? e).join(", ") }, { head: "Last delivery", cell: () => <Tag tone="grey">Not sending yet</Tag> }, { head: "Actions", hideHead: true, right: true, cell: remove },
        ]} phone={(h) => <><span className="stack grow"><strong className="break">{h.url}</strong><span className="small muted">{h.events.map((e) => EVENTS[e] ?? e).join(", ")}</span></span>{remove(h)}</>} /> : <p className="muted">No webhooks yet.</p>}</Load></section>
      {open === "key" && <CreateKey onClose={() => setOpen(undefined)} onMade={async (value) => { setSecret({ title: "Copy your new key now", value, copy: "Copy key" }); await keys.reload(); }} />}
      {open === "hook" && <AddHook onClose={() => setOpen(undefined)} onMade={async (value) => { setSecret({ title: "Copy your signing secret now", value, copy: "Copy secret" }); await hooks.reload(); }} />}
      {off && <Confirm risky title={`Revoke ${off.name}?`} yes="Revoke key" busy="Revoking" no="Keep it" onClose={() => setOff(undefined)} onYes={async () => { await api.post(`/marketplace/api-keys/${off.id}/revoke`); await keys.reload(); toast.done(`${off.name} revoked`); }}>Anything using this key stops working straight away. You can’t turn it back on.</Confirm>}
      {gone && <Confirm risky title="Remove this webhook?" yes="Remove webhook" busy="Removing" no="Keep it" onClose={() => setGone(undefined)} onYes={async () => { await api.post(`/marketplace/webhooks/${gone.id}/remove`); await hooks.reload(); toast.done("Webhook removed"); }}><span className="break">{gone.url}</span></Confirm>}
    </>
  );
}

function Secret({ title, value, copy, onDone }: { title: string; value: string; copy: string; onDone: () => void }) {
  const toast = useToast();
  return (
    <section className="panel night on-night" style={{ gap: 16 }} role="status"><div className="line between top"><div className="stack g6"><h2 className="h3">{title}</h2><p className="muted">You won’t be able to see it again.</p></div><Button kind="on-dark-quiet" size={44} onClick={onDone}>Done</Button></div>
      <div className="row g12"><code className="secret" tabIndex={0}>{value}</code><Button kind="marigold" onClick={() => void navigator.clipboard.writeText(value).then(() => toast.saved("Copied"), () => toast.failed("Your browser didn’t allow copying. Select the text instead."))}>{copy}</Button></div></section>
  );
}
function CreateKey({ onClose, onMade }: { onClose: () => void; onMade: (value: string) => Promise<void> }) {
  const [name, setName] = useState("");
  const save = useAction(async () => { const made = await api.post<{ apiKey: string }>("/marketplace/api-keys", { name, scopes: ["employee.read"] }); await onMade(made.apiKey); onClose(); });
  return <FormModal title="Create key" onClose={onClose} action={save} submit="Create key" busy="Creating" fields={["name"]}><TextField label="What will use it?" value={name} onChange={setName} error={save.fields.name} placeholder="Data warehouse" maxLength={80} autoFocus /><p>It can read names, codes, departments and job titles. It can’t read pay, or change anything.</p></FormModal>;
}
function AddHook({ onClose, onMade }: { onClose: () => void; onMade: (value: string) => Promise<void> }) {
  const [url, setUrl] = useState("");
  const [events, setEvents] = useState(["payroll.approved"]);
  const save = useAction(async () => { const made = await api.post<{ signingSecret: string }>("/marketplace/webhooks", { url, events }); await onMade(made.signingSecret); onClose(); });
  return <FormModal title="Add webhook" onClose={onClose} action={save} submit="Add webhook" busy="Adding" fields={["url"]}><TextField label="Address" type="url" value={url} onChange={setUrl} error={save.fields.url} placeholder="https://hooks.example.com/payroll" autoFocus /><fieldset className="field"><legend>Send when</legend><div className="stack">{Object.entries(EVENTS).map(([key, label]) => <Tick key={key} checked={events.includes(key)} onChange={(on) => setEvents(on ? [...events, key] : events.filter((e) => e !== key))}>{label}</Tick>)}</div></fieldset></FormModal>;
}
