"use client";
import { useState } from "react";
import { Banner, Button, Load, PageHead, Tag, type Tone } from "@/components/ui";
import { Icon, type IconName } from "@/components/icon";
import { useToast } from "@/components/overlays";
import { api } from "@/lib/api";
import { useData } from "@/lib/hooks";

type App = { id: string; name: string; category: string; description: string; requested: boolean };
const LOOKS: Record<string, [IconName, Tone]> = { tally: ["rupee", "teal"], "zoho-books": ["scales", "info"], "biometric-sync": ["clock", "check"], bgv: ["shield", "violet"], "bank-payouts": ["card", "good"], "slack-notify": ["message", "pink"] };

export default function Integrations() {
  const toast = useToast();
  const apps = useData<App[]>("/marketplace/apps");
  const [busy, setBusy] = useState("");
  const ask = async (app: App) => { setBusy(app.id); try { await api.post(`/marketplace/apps/${app.id}/request`); await apps.reload(); toast.done(`${app.name} requested`); } catch (e) { toast.failed((e as Error).message); } finally { setBusy(""); } };
  return (
    <>
      <PageHead title="Integrations" lead="Connect the tools you already use."><Button kind="second" icon="key" href="/integrations/developer">API keys</Button></PageHead>
      <Banner tone="info" title="These connections aren’t ready yet">Tell us which ones you want first. Until then, download files from Payroll and Compliance, or use an API key.</Banner>
      <Load from={apps} label="integrations">{(rows) => <ul className="plain grid cols-tools">{rows.map((app) => { const [icon, tone] = LOOKS[app.id] ?? ["plug", "teal"]; return (
        <li key={app.id} className="panel g16"><div className="line between top g12"><span className={`leaf s52 ${tone}`}><Icon name={icon} size={26} /></span>{app.requested ? <Tag tone="check">Requested</Tag> : <Tag tone="grey">{app.category}</Tag>}</div>
          <div className="stack grow"><strong className="item">{app.name}</strong><span>{app.description}</span></div><div>{app.requested ? <span className="muted">You asked for this one.</span> : <Button size={44} kind="second" busy={busy === app.id} label={`Ask for ${app.name}`} onClick={() => void ask(app)}>Ask for this</Button>}</div></li>); })}</ul>}</Load>
    </>
  );
}
