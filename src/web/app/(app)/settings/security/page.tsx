"use client";
import { useEffect, useState } from "react";
import { encode } from "uqr";
import { Banner, Button, Load, Table, Tag } from "@/components/ui";
import { FormError, Switch, TextField } from "@/components/fields";
import { Confirm, FormModal, Modal, useToast } from "@/components/overlays";
import { SettingsHead } from "@/components/settings-head";
import { useSession } from "@/lib/session";
import { api, saveFile, session } from "@/lib/api";
import { useAction, useData, wrong } from "@/lib/hooks";
import { ago, plural } from "@/lib/format";
import type { Settings } from "@/lib/types";

type Device = { id: string; device: string; signedInAt: string; lastUsedAt: string | null; current: boolean };

export default function Security() {
  const { me, can } = useSession();
  return (
    <>
      <SettingsHead />
      {me.mfaSetupRequired && <Banner tone="check" title="Set up two-step sign-in to carry on">Your workspace needs it for your role. Have your phone with you. It takes about a minute.</Banner>}
      {can("tenant.admin") && <Rules />}
      <You />
      {!me.mfaSetupRequired && <Devices />}
    </>
  );
}

/** Switches work straight away, so each one can be undone from the message that confirms it. */
function Rules() {
  const { refresh } = useSession();
  const toast = useToast();
  const settings = useData<Settings>("/settings");
  const [busy, setBusy] = useState("");
  const [asking, setAsking] = useState<{ key: keyof Settings; title: string; body: string; yes: string }>();
  const save = async (key: keyof Settings, on: boolean) => {
    setBusy(key);
    try { settings.set(await api.put<Settings>("/settings", { [key]: on })); toast.done(on ? "Turned on" : "Turned off", () => api.put<Settings>("/settings", { [key]: !on }).then(settings.set)); await refresh(); }
    catch (e) { toast.failed((e as Error).message); } finally { setBusy(""); }
  };
  const row = (s: Settings, key: keyof Settings, label: string, hint: string, ask?: { when: boolean; title: string; body: string; yes: string }) =>
    <Switch label={label} hint={hint} checked={s[key] as boolean} disabled={busy === key} onChange={(on) => (ask && ask.when === on ? setAsking({ key, ...ask }) : void save(key, on))} />;
  return (
    <Load from={settings} label="security settings">{(s) => (
      <div className="grid cols-wide" style={{ gap: 24, alignItems: "start" }}>
        <section className="panel" style={{ gap: 20 }}><h2>Signing in</h2>
          {row(s, "mfaForAdmins", "Two-step sign-in for admins", "Needed for owner, HR and payroll roles", { when: false, title: "Turn off two-step sign-in for admins?", body: "Then a stolen password is enough to reach everyone’s pay and bank details.", yes: "Turn it off" })}
          {row(s, "mfaForEveryone", "Two-step sign-in for everyone", `${s.usersWithMfa} of ${plural(s.users, "person", "people")} use it today`, { when: true, title: "Ask everyone to use two-step sign-in?", body: `${plural(s.users - s.usersWithMfa, "person", "people")} will have to set it up before they can do anything else.`, yes: "Turn it on" })}
          <div className="line between g16" style={{ minHeight: 44 }}><div className="stack"><span className="semi">Single sign-on</span><span className="small muted">{s.ssoEnabled ? "People can use their work account" : "Whoever runs the server sets this up"}</span></div><Tag tone={s.ssoEnabled ? "good" : "grey"}>{s.ssoEnabled ? "On" : "Not set up"}</Tag></div>
          {row(s, "emailNewDevices", "Tell people about new devices", s.emailEnabled ? "Sent to the person, by email and in the app" : "Shown in the app. Email isn’t set up on this server")}</section>
        <section className="panel" style={{ gap: 20 }}><h2>Payroll safety</h2>
          {row(s, "secondApproverForPayroll", "Second person approves payroll", "Nobody can approve a run they prepared", { when: false, title: "Let one person run payroll alone?", body: "Then the same person can prepare, approve and pay a run. Nobody else has to look at it.", yes: "Turn it off" })}
          {row(s, "secondApproverForBankChanges", "Second person approves bank changes", "Applies to every employee account", { when: false, title: "Let one person change bank accounts alone?", body: "Changed bank details are the most common way salaries get stolen.", yes: "Turn it off" })}
          {row(s, "flagSharedBankAccounts", "Flag shared bank accounts", "Checked before each run")}
          {row(s, "unrecordedDaysAreUnpaid", "Don’t pay for days with no clock-in", "Leave, holidays and weekends are still paid")}
          <div className="line between g16" style={{ minHeight: 44 }}><div className="stack"><span className="semi">Hide PAN and bank numbers</span><span className="small muted">Showing one is recorded</span></div><Tag tone="good">Always on</Tag></div></section>
        {asking && <Confirm title={asking.title} yes={asking.yes} busy="Saving" no="Leave it" onClose={() => setAsking(undefined)} onYes={() => save(asking.key, !s[asking.key])}>{asking.body}</Confirm>}
      </div>
    )}</Load>
  );
}

function You() {
  const { me, refresh } = useSession();
  const toast = useToast();
  const [open, setOpen] = useState<"off" | "password">();
  const [key, setKey] = useState<SetupKey>();
  // Each request makes a new key and drops the last one, so it belongs to the press and not to the window opening.
  const begin = useAction(async () => { try { setKey(await api.post<SetupKey>("/me/mfa/enroll")); } catch (e) { toast.failed((e as Error).message); } });
  return (
    <section className="stack g8"><h2>Your sign-in</h2>
      <ul className="lines"><li><div className="stack grow-260"><strong className="item">Two-step sign-in</strong><span className="muted">{me.mfaEnabled ? "We ask for a code from your phone when you sign in." : "Add a code from your phone, so a stolen password isn’t enough."}</span></div>{me.mfaEnabled ? <><Tag tone="good">On</Tag><Button kind="quiet" size={44} onClick={() => setOpen("off")}>Turn off</Button></> : <Button size={44} busy={begin.busy} onClick={() => void begin.run()}>Set it up</Button>}</li>
        {!me.mfaSetupRequired && <li><div className="stack grow-260"><strong className="item">Password</strong><span className="muted">Changing it signs out your other devices.</span></div><Button kind="second" size={44} onClick={() => setOpen("password")}>Change password</Button></li>}</ul>
      {key && <SetUp start={key} onClose={() => setKey(undefined)} onDone={refresh} />}
      {open === "off" && <TurnOff onClose={() => setOpen(undefined)} onDone={refresh} />}
      {open === "password" && <ChangePassword email={me.email} onClose={() => setOpen(undefined)} />}
    </section>
  );
}

function Qr({ text }: { text: string }) {
  const { data, size } = encode(text, { border: 3 });
  const path = data.map((row, y) => row.map((dark, x) => (dark ? `M${x} ${y}h1v1h-1z` : "")).join("")).join("");
  return <svg viewBox={`0 0 ${size} ${size}`} width={200} height={200} role="img" aria-label="Code to scan with your authenticator app" style={{ background: "#fff", borderRadius: 16, alignSelf: "center" }} shapeRendering="crispEdges"><path d={path} fill="#0a2e2b" /></svg>;
}

type SetupKey = { secret: string; otpauth: string };
function SetUp({ start, onClose, onDone }: { start: SetupKey; onClose: () => void; onDone: () => Promise<void> }) {
  const [code, setCode] = useState("");
  const [backup, setBackup] = useState<string[]>();
  const [kept, setKept] = useState(false);
  const toast = useToast();
  const check = useAction(async () => { if (code.replace(/\s/g, "").length !== 6) throw wrong({ code: "Enter the 6 numbers from the app." }); setBackup((await api.post<{ backupCodes: string[] }>("/me/mfa/verify", { code: code.replace(/\s/g, "") })).backupCodes); });
  // Two-step sign-in is already on here. Closing without the codes would leave no way in without the phone.
  if (backup) return (
    <Modal title="Keep these backup codes" onClose={() => (kept ? void onDone().then(onClose) : toast.failed("Save your backup codes first."))}><p>Each one signs you in once, if you lose your phone. We can’t show them again.</p>
      <ul className="codes">{backup.map((c) => <li key={c}><code>{c}</code></li>)}</ul>
      <div className="row g10"><Button kind="second" size={44} icon="download" onClick={() => { saveFile(new Blob([`India HCM backup codes\n\n${backup.join("\n")}\n`], { type: "text/plain" }), "india-hcm-backup-codes.txt"); setKept(true); }}>Download</Button><Button kind="second" size={44} onClick={() => void navigator.clipboard.writeText(backup.join("\n")).then(() => { setKept(true); toast.saved("Copied"); }, () => toast.failed("Your browser didn’t allow copying."))}>Copy</Button></div>
      <label className="tick"><input type="checkbox" checked={kept} onChange={(e) => setKept(e.target.checked)} /><span>I’ve saved them somewhere safe</span></label>
      <div className="row end"><Button disabled={!kept} onClick={() => void onDone().then(onClose)}>Finish</Button></div></Modal>
  );
  return (
    <Modal title="Set up two-step sign-in" onClose={onClose}><form className="stack g16" onSubmit={check.submit} noValidate>
      <p>Open an authenticator app on your phone, such as Google Authenticator or Microsoft Authenticator, and scan this.</p><Qr text={start.otpauth} />
      <p className="small muted">On this phone? <a href={start.otpauth}>Open the app</a>, or type this key into it: <code className="break">{start.secret.match(/.{1,4}/g)!.join(" ")}</code></p><TextField label="Code from the app" value={code} onChange={setCode} error={check.fields.code} inputMode="numeric" autoComplete="one-time-code" maxLength={7} /><FormError action={check} fields={["code"]} />
      <div className="row end g10"><Button kind="quiet" onClick={onClose}>Cancel</Button><Button type="submit" busy={check.busy}>Turn it on</Button></div></form></Modal>
  );
}
function TurnOff({ onClose, onDone }: { onClose: () => void; onDone: () => Promise<void> }) {
  const toast = useToast();
  const [form, setForm] = useState({ password: "", code: "" });
  const save = useAction(async () => { await api.post("/me/mfa/disable", form); await onDone(); toast.done("Two-step sign-in is off"); onClose(); });
  return <FormModal title="Turn off two-step sign-in?" onClose={onClose} action={save} submit="Turn it off" busy="Turning off" cancel="Keep it on" fields={["password", "code"]}><p>If your role needs it, we’ll ask you to set it up again straight away. That’s how you move it to a new phone.</p><TextField label="Password" type="password" value={form.password} onChange={(password) => setForm({ ...form, password })} error={save.fields.password} autoComplete="current-password" /><TextField label="Code from the app" value={form.code} onChange={(code) => setForm({ ...form, code })} error={save.fields.code} hint="Or one of your backup codes" autoComplete="one-time-code" /></FormModal>;
}
function ChangePassword({ email, onClose }: { email: string; onClose: () => void }) {
  const toast = useToast();
  const [form, setForm] = useState({ currentPassword: "", password: "" });
  const save = useAction(async () => { await api.post("/me/password", { ...form, refreshToken: session.refreshToken }); toast.done("Password changed"); onClose(); });
  return <FormModal title="Change password" onClose={onClose} action={save} submit="Change password" busy="Changing" fields={["currentPassword", "password"]}><input type="hidden" name="username" value={email} autoComplete="username" readOnly /><TextField label="Password now" type="password" value={form.currentPassword} onChange={(currentPassword) => setForm({ ...form, currentPassword })} error={save.fields.currentPassword} autoComplete="current-password" /><TextField label="New password" type="password" value={form.password} onChange={(password) => setForm({ ...form, password })} error={save.fields.password} hint="10 characters or more" autoComplete="new-password" /></FormModal>;
}

function Devices() {
  const toast = useToast();
  const [devices, setDevices] = useState<Device[]>();
  const [error, setError] = useState("");
  const [asking, setAsking] = useState(false);
  const load = () => api.post<Device[]>("/me/sessions/list", { refreshToken: session.refreshToken }).then((d) => { setDevices(d); setError(""); }, (e: Error) => setError(e.message));
  useEffect(() => { void load(); }, []);
  const out = async (d: Device) => { try { await api.post(`/me/sessions/${d.id}/revoke`); await load(); toast.done(`${d.device} signed out`); } catch (e) { toast.failed((e as Error).message); } };
  const last = (d: Device) => (d.current ? <Tag tone="teal">This device</Tag> : ago(d.lastUsedAt ?? d.signedInAt));
  const act = (d: Device) => !d.current && <Button kind="second" size={44} label={`Sign out ${d.device}`} onClick={() => void out(d)}>Sign out</Button>;
  const rows = [...(devices ?? [])].sort((a, b) => Number(b.current) - Number(a.current) || (b.lastUsedAt ?? b.signedInAt).localeCompare(a.lastUsedAt ?? a.signedInAt));
  return (
    <section className="stack g8"><div className="row between g12"><h2>Your devices</h2>{rows.length > 1 && <Button kind="risky" size={44} onClick={() => setAsking(true)}>Sign out everywhere else</Button>}</div>
      {error ? <p role="alert" className="error">{error}</p> : <Table label="Your devices" rows={rows} rowKey={(d) => d.id} columns={[{ head: "Device", width: "40%", cell: (d) => <strong>{d.device}</strong> }, { head: "Signed in", cell: (d) => ago(d.signedInAt) }, { head: "Last active", cell: last }, { head: "Actions", hideHead: true, right: true, width: "18%", cell: act }]} phone={(d) => <><span className="stack grow"><strong>{d.device}</strong><span className="small muted">Signed in {ago(d.signedInAt).toLowerCase()}</span></span>{d.current ? last(d) : act(d)}</>} />}
      <p className="muted">A device you sign out can finish what it’s doing for up to 30 minutes.</p>
      {asking && <Confirm title="Sign out everywhere else?" yes="Sign out the others" busy="Signing out" onClose={() => setAsking(false)} onYes={async () => { await api.post("/me/sessions/revoke-others", { refreshToken: session.refreshToken }); await load(); toast.done("Your other devices are signed out"); }}>You stay signed in here. {plural(rows.length - 1, "other device")} will need your password again.</Confirm>}
    </section>
  );
}
