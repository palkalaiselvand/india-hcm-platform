"use client";
import { useRouter } from "next/navigation";
import { useEffect, useState } from "react";
import { Icon } from "@/components/icon";
import { Button, Load, Pages, Person, Skeleton, StatusTag, Switcher, Table, Tag } from "@/components/ui";
import { PersonField, SelectField, TextField, type PersonOption } from "@/components/fields";
import { Confirm, FormModal, Menu, useToast, type MenuItem } from "@/components/overlays";
import { InviteLink, type Invited } from "@/components/invite-link";
import { SettingsHead } from "@/components/settings-head";
import { useSession } from "@/lib/session";
import { api } from "@/lib/api";
import { useAction, useData } from "@/lib/hooks";
import { ago, firstName, plural } from "@/lib/format";

type User = { id: string; fullName: string; email: string; role: string; roleLabel: string; employeeCode: string | null; status: string; mfaEnabled: boolean; lastSeenAt: string | null };
const ROLES: [string, string][] = [["TenantAdmin", "Workspace owner"], ["HrAdmin", "HR admin"], ["PayrollAdmin", "Payroll admin"], ["Manager", "Manager"], ["Auditor", "Auditor, read only"], ["Employee", "Employee"]];
/** Owner, HR admin, payroll admin, manager, auditor. The API decides; this only explains. */
const CAN: [string, boolean[]][] = [["Edit people", [true, true, false, false, false]], ["Prepare payroll", [true, false, true, false, false]], ["Approve payroll", [true, false, false, false, false]], ["Approve team leave", [true, true, false, true, false]], ["Publish tax rules", [true, false, false, false, false]], ["See the audit log", [true, true, false, false, true]]];
const SIZE = 25;

export default function UsersAndRoles() {
  const { can } = useSession();
  const router = useRouter();
  const admin = can("tenant.admin");
  useEffect(() => { if (!admin) router.replace("/settings/security"); }, [admin, router]);
  return admin ? <Users /> : <Skeleton label="settings" />;
}

function Users() {
  const { me } = useSession();
  const toast = useToast();
  const users = useData<User[]>("/users");
  const [view, setView] = useState<"wide" | "own">("wide");
  const [page, setPage] = useState(1);
  const [inviting, setInviting] = useState(false);
  const [link, setLink] = useState<{ name: string; link: Invited; reset: boolean }>();
  const [open, setOpen] = useState<{ user: User; what: "role" | "off" | "mfa" }>();
  const all = users.data ?? [];
  const wide = all.filter((u) => u.role !== "Employee");
  const active = wide.filter((u) => u.status === "Active").length;
  const rows = (view === "wide" ? wide : all.filter((u) => u.role === "Employee")).slice().sort((a, b) => Number(a.status === "Disabled") - Number(b.status === "Disabled") || a.fullName.localeCompare(b.fullName));
  const send = async (u: User) => { try { const made = await api.post<{ link: Invited }>(`/users/${u.id}/link`); setLink({ name: u.fullName, link: made.link, reset: u.status !== "Invited" }); } catch (e) { toast.failed((e as Error).message); } };
  const back = async (u: User) => { try { await api.post(`/users/${u.id}/enable`); await users.reload(); toast.done(`${firstName(u.fullName)} can sign in again`); } catch (e) { toast.failed((e as Error).message); } };
  const menu = (u: User): MenuItem[] => u.status === "Disabled" ? [{ label: "Give access back", icon: "check", onClick: () => void back(u) }] : [
    { label: "Change role", icon: "edit", onClick: () => setOpen({ user: u, what: "role" }) }, { label: u.status === "Invited" ? "New invitation link" : "Password reset link", icon: "key", onClick: () => void send(u) },
    ...(u.mfaEnabled ? [{ label: "Reset two-step sign-in", icon: "shield" as const, onClick: () => setOpen({ user: u, what: "mfa" as const }) }] : []), { label: "Remove access", icon: "lock", risky: true, onClick: () => setOpen({ user: u, what: "off" }) },
  ];
  const step = (u: User) => (u.status !== "Active" ? <StatusTag status={u.status} /> : u.mfaEnabled ? <Tag tone="good">On</Tag> : u.role === "Employee" ? <Tag tone="grey">Off</Tag> : <Tag tone="check">Not set up</Tag>);
  const act = (u: User) => u.id === me.userId ? <span className="muted">You</span> : <Menu label={`Actions for ${u.fullName}`} items={menu(u)} />;
  return (
    <>
      <SettingsHead />
      <Load from={users} label="users">{() => <section className="stack g16"><div className="row between g12"><div className="stack g2"><h2>{plural(active, "person", "people")} can manage this workspace</h2><p className="muted">Everyone else can only see their own pay, leave and profile.</p></div><Button icon="plus" onClick={() => setInviting(true)}>Invite someone</Button></div>
        <Switcher label="Users" value={view} onChange={(v) => { setView(v); setPage(1); }} options={[["wide", "Can manage", wide.length], ["own", "Employees with a sign-in", all.length - wide.length]]} />
        {rows.length ? <Table label="Users" rows={rows.slice((page - 1) * SIZE, page * SIZE)} rowKey={(u) => u.id} columns={[
          { head: "Person", width: "32%", cell: (u) => <Person name={u.fullName} detail={u.email} /> }, { head: "Role", width: "24%", cell: (u) => <strong>{u.roleLabel}</strong> }, { head: "Two-step sign-in", width: "18%", cell: step }, { head: "Last seen", cell: (u) => (u.lastSeenAt ? ago(u.lastSeenAt) : "Not yet") }, { head: "Actions", hideHead: true, right: true, width: "12%", cell: act },
        ]} phone={(u) => <><span className="grow" style={{ minWidth: 0 }}><Person name={u.fullName} detail={u.roleLabel} /></span><span className="line g8">{step(u)}{act(u)}</span></>} /> : <p className="muted">No employee has a sign-in yet. Invite them from their profile, or here.</p>}
        {rows.length > SIZE && <Pages page={page} size={SIZE} total={rows.length} onChange={setPage} />}</section>}</Load>
      <section className="stack g8"><h2>What each role can do</h2><div className="table-wrap" role="region" aria-label="What each role can do" tabIndex={0}><table className="table" style={{ minWidth: 760 }}><thead><tr><td style={{ width: "28%" }} />{["Owner", "HR admin", "Payroll admin", "Manager", "Auditor"].map((r) => <th key={r} scope="col" className="c">{r}</th>)}</tr></thead>
        <tbody>{CAN.map(([what, who]) => <tr key={what}><th scope="row"><strong>{what}</strong></th>{who.map((yes, i) => <td key={i} className="c">{yes ? <><Icon name="check" className="yes" /><span className="sr">Yes</span></> : <span className="muted">No</span>}</td>)}</tr>)}</tbody></table></div></section>
      {inviting && <Invite onClose={() => setInviting(false)} onDone={async (name, made) => { setInviting(false); setLink({ name, link: made, reset: false }); await users.reload(); }} />}
      {link && <InviteLink {...link} onClose={() => setLink(undefined)} />}
      {open?.what === "role" && <ChangeRole user={open.user} onClose={() => setOpen(undefined)} onSaved={users.reload} />}
      {open?.what === "off" && <Confirm risky title={`Remove ${firstName(open.user.fullName)}’s access?`} yes="Remove access" busy="Removing" no="Keep access" onClose={() => setOpen(undefined)} onYes={async () => { await api.post(`/users/${open.user.id}/disable`); await users.reload(); toast.done(`${firstName(open.user.fullName)} can’t sign in any more`, () => back(open.user)); }}>They are signed out everywhere and can’t sign in. Their employee record and pay stay as they are.</Confirm>}
      {open?.what === "mfa" && <Confirm title={`Reset two-step sign-in for ${firstName(open.user.fullName)}?`} yes="Reset it" busy="Resetting" onClose={() => setOpen(undefined)} onYes={async () => { await api.post(`/users/${open.user.id}/reset-mfa`); await users.reload(); toast.done("Two-step sign-in reset"); }}>Do this only if they lost their phone and their backup codes. Check it’s really them first. Until they set it up again, their password alone signs them in.</Confirm>}
    </>
  );
}

function Invite({ onClose, onDone }: { onClose: () => void; onDone: (name: string, link: Invited) => Promise<void> }) {
  const [form, setForm] = useState({ fullName: "", email: "", role: "Employee" });
  const [person, setPerson] = useState<PersonOption | null>(null);
  const save = useAction(async () => { const made = await api.post<{ link: Invited }>("/users/invite", { ...form, employeeCode: person?.employeeCode }); await onDone(form.fullName, made.link); });
  const f = save.fields;
  const outside = form.role === "Auditor";
  return <FormModal title="Invite someone" onClose={onClose} action={save} submit="Send invitation" busy="Sending" fields={["fullName", "email", "role", "employeeCode"]}><SelectField label="Role" value={form.role} onChange={(role) => setForm({ ...form, role })} options={ROLES} error={f.role} />
    {!outside && <PersonField label={form.role === "Employee" ? "Employee record" : "Employee record (optional)"} value={person} onChange={(p) => { setPerson(p); if (p && !form.fullName) setForm({ ...form, fullName: p.fullName }); }} error={f.employeeCode} hint="Links their own pay and leave to this sign-in" />}
    <TextField label="Name" value={form.fullName} onChange={(fullName) => setForm({ ...form, fullName })} error={f.fullName} maxLength={120} /><TextField label="Email" type="email" value={form.email} onChange={(email) => setForm({ ...form, email })} error={f.email} /></FormModal>;
}
function ChangeRole({ user, onClose, onSaved }: { user: User; onClose: () => void; onSaved: () => Promise<void> }) {
  const toast = useToast();
  const [role, setRole] = useState(user.role);
  const save = useAction(async () => { await api.post(`/users/${user.id}/role`, { role }); await onSaved(); toast.done(`${firstName(user.fullName)} is now ${ROLES.find(([r]) => r === role)?.[1].toLowerCase()}`); onClose(); });
  return <FormModal title={`Change ${firstName(user.fullName)}’s role`} onClose={onClose} action={save} submit="Change role" busy="Changing" fields={["role"]}><SelectField label="Role" value={role} onChange={setRole} options={ROLES} error={save.fields.role} /><p className="muted">The new role starts straight away.</p></FormModal>;
}
