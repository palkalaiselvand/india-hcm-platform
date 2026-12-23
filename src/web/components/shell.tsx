"use client";
import Link from "next/link";
import { usePathname, useRouter } from "next/navigation";
import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from "react";
import { Icon, Logo, type IconName } from "./icon";
import { Avatar, Button, Chip, Load, NoAccess, State, type Tone } from "./ui";
import { TextField } from "./fields";
import { Drawer, Toasts } from "./overlays";
import { SignedIn, themes, useSession } from "@/lib/session";
import { api, query } from "@/lib/api";
import { useAction, useData, useDebounced } from "@/lib/hooks";
import { NAV, PHONE_NAV, allowed, isCurrent, navFor, sideNavFor } from "@/lib/nav";
import { ago, firstName } from "@/lib/format";

type Frame = { openAlerts: () => void; approvals: number; recount: () => void };
const FrameContext = createContext<Frame>({ openAlerts: () => undefined, approvals: 0, recount: () => undefined });
export const useFrame = () => useContext(FrameContext);

export function AppShell({ children }: { children: ReactNode }) {
  return (
    <SignedIn waiting={<div className="frame" aria-busy="true" />}
      failed={(error, retry) => <div className="frame"><main className="main"><State icon={error.offline ? "plug" : "warning"} tone={error.offline ? "check" : "problem"} title={error.offline ? "You’re offline" : "This page didn’t load"} action={<Button size={44} onClick={retry}>Try again</Button>}>{error.message}</State></main></div>}>
      <Toasts><Inside>{children}</Inside></Toasts>
    </SignedIn>
  );
}

function Inside({ children }: { children: ReactNode }) {
  const { me, can } = useSession();
  const path = usePathname();
  const [panel, setPanel] = useState<"alerts" | "ask" | "search" | null>(null);
  const decides = can("leave.approve", "payroll.approve", "paydetails.manage", "tax.manage");
  const count = useData<{ count: number }>(decides && !me.mfaSetupRequired ? "/approvals/count" : null);
  const { reload } = count;
  const recount = useCallback(() => void reload(), [reload]);
  // The count is fresh each time someone moves to another page.
  useEffect(() => { recount(); }, [path, recount]);

  useEffect(() => {
    const open = (e: KeyboardEvent) => { if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "k") { e.preventDefault(); setPanel("search"); } };
    window.addEventListener("keydown", open);
    return () => window.removeEventListener("keydown", open);
  }, []);

  const approvals = count.data?.count ?? 0;
  const frame = useMemo<Frame>(() => ({ openAlerts: () => setPanel("alerts"), approvals, recount }), [approvals, recount]);
  const close = () => setPanel(null);
  // The API refuses these too. This saves showing a page that cannot load.
  const closed = NAV.some((group) => group.items.some((item) => isCurrent(item.href, path) && !allowed(item, can)));
  return (
    <FrameContext.Provider value={frame}>
      <a className="sr" href="#main">Skip to the page</a>
      <div className="frame signed-in has-menu">
        <SideNav approvals={approvals} />
        <div className="sheet"><div className="paper"><TopBar onOpen={setPanel} /><main id="main" className="main">{closed ? <NoAccess page /> : children}</main></div></div>
        <nav className="bottom-nav" aria-label="Main">
          {PHONE_NAV.map((item) => (
            <Link key={item.href} href={item.href} aria-current={isCurrent(item.href, path) ? "page" : undefined}><span><Icon name={item.icon} size={24} /></span>{item.label}</Link>
          ))}
        </nav>
      </div>
      {panel === "alerts" && <Alerts onClose={close} />}
      {panel === "ask" && <Ask onClose={close} />}
      {panel === "search" && <Search onClose={close} />}
    </FrameContext.Provider>
  );
}

function SideNav({ approvals }: { approvals: number }) {
  const { me, can } = useSession();
  const path = usePathname();
  return (
    <nav className="side-nav on-night" aria-label="Main">
      <div className="line g12" style={{ padding: "0 8px" }}><Logo /><div className="stack"><strong className="item wide">India HCM</strong><span className="small" style={{ color: "var(--night-muted)" }}>{me.tenant}</span></div></div>
      {sideNavFor(can).map((group) => (
        <div key={group.label ?? "top"} className="group">{group.label && <span>{group.label}</span>}
          {group.items.map((item) => (
            <Link key={item.href} href={item.href} className="nav" aria-current={isCurrent(item.href, path) ? "page" : undefined}><Icon name={item.icon} /><span>{item.label}</span>
              {item.href === "/approvals" && approvals > 0 && <span className="count" aria-label={`${approvals} waiting`}>{approvals}</span>}</Link>
          ))}
        </div>
      ))}
    </nav>
  );
}

function TopBar({ onOpen }: { onOpen: (panel: "alerts" | "ask" | "search") => void }) {
  const { me } = useSession();
  return (
    <div className="top-bar no-print">
      <button type="button" className="search-pill" onClick={() => onOpen("search")}><Icon name="search" /><span className="grow">Find a person, payslip or action</span><kbd>Ctrl K</kbd></button>
      <div className="line g8" style={{ marginLeft: "auto" }}>
        <Button kind="soft" size={44} icon="message" onClick={() => onOpen("ask")}>Ask</Button>
        <AlertButton onClick={() => onOpen("alerts")} unread={me.unread} size={44} />
        <AccountMenu />
      </div>
    </div>
  );
}

export function AlertButton({ onClick, unread, size = 48 }: { onClick: () => void; unread: number; size?: number }) {
  return (
    <span className="tip right"><button type="button" className="round-link" style={{ width: size, height: size }} aria-label={unread ? `Notifications, ${unread} unread` : "Notifications"} onClick={onClick}>
      <Icon name="bell" size={22} />{unread > 0 && <span className="dot" />}</button><span className="tip-text" aria-hidden="true">Notifications</span></span>
  );
}

/** Who is signed in, their own pay, and the way out. */
function AccountMenu() {
  const { me, signOut } = useSession();
  const [open, setOpen] = useState(false);
  const [dark, setDark] = useState(false);
  const box = useRef<HTMLSpanElement>(null);
  useEffect(() => {
    if (!open) return;
    const away = (e: MouseEvent) => { if (!box.current?.contains(e.target as Node)) setOpen(false); };
    const esc = (e: KeyboardEvent) => { if (e.key === "Escape") { setOpen(false); box.current?.querySelector("button")?.focus(); } };
    document.addEventListener("mousedown", away); document.addEventListener("keydown", esc);
    return () => { document.removeEventListener("mousedown", away); document.removeEventListener("keydown", esc); };
  }, [open]);
  const close = () => setOpen(false);
  return (
    <span ref={box} style={{ position: "relative", display: "inline-flex" }}>
      <button type="button" aria-label={`${me.fullName}, your account`} aria-expanded={open} onClick={() => { setDark(themes.dark); setOpen(!open); }}
        style={{ border: 0, padding: 0, background: "none", cursor: "pointer", borderRadius: 22 }}><Avatar name={me.fullName} /></button>
      {open && (
        <div className="menu" style={{ width: 280 }}>
          <div className="stack" style={{ padding: "8px 12px" }}><strong className="break">{me.fullName}</strong><span className="small muted break">{me.email}</span><span className="small muted">{me.roleLabel}</span></div><hr />
          <Link href="/my-pay" onClick={close}><Icon name="rupee" />My pay</Link>
          <Link href="/more/details" onClick={close}><Icon name="person" />My details</Link>
          <Link href="/settings/security" onClick={close}><Icon name="lock" />Password and security</Link>
          <button type="button" onClick={() => { themes.set(!dark); setDark(!dark); }}><Icon name="eye" />{dark ? "Light mode" : "Dark mode"}</button><hr />
          <button type="button" onClick={() => void signOut()}><Icon name="next" />Sign out</button>
        </div>
      )}
    </span>
  );
}

/* ---- Notifications ---- */

export type Alert = { id: string; subject: string; body: string; createdAt: string; read: boolean };
const LOOKS: [RegExp, IconName, Tone][] = [
  [/declin|sent back|couldn’t|failed|wrong/i, "warning", "problem"], [/payslip|payroll|salary|bank/i, "rupee", "teal"], [/leave|holiday|attendance/i, "calendar", "check"],
  [/claim|expense/i, "receipt", "good"], [/tax rule/i, "scales", "info"], [/sign-in|password|two-step/i, "lock", "violet"],
];
function AlertList({ items }: { items: Alert[] }) {
  if (!items.length) return <State icon="check" tone="good" title="All caught up">News about your pay, leave and claims will show up here.</State>;
  return (
    <ul className="plain stack">{items.map((a) => {
      const [, icon, tone] = LOOKS.find(([words]) => words.test(a.subject)) ?? [null, "bell" as IconName, "info" as Tone];
      return (
        <li key={a.id} className="line top g12" style={{ padding: "12px 0", borderTop: "1px solid var(--line)" }}><Chip icon={icon} tone={tone} />
          <span className="stack grow"><strong>{a.subject}</strong>{a.body && <span className="break">{a.body}</span>}<span className="small muted">{ago(a.createdAt)}</span></span>
          {!a.read && <span role="img" aria-label="New" className="dot" style={{ marginTop: 8 }} />}</li>
      );
    })}</ul>
  );
}

/** The list and "Mark all as read", for the side panel and the phone page. */
export function useAlerts() {
  const { refresh } = useSession();
  const alerts = useData<Alert[]>("/me/notifications");
  const read = useAction(async () => { await api.post("/me/notifications/read"); await alerts.reload(); await refresh(); });
  return {
    list: <Load from={alerts} label="notifications">{(items) => <AlertList items={items} />}</Load>,
    markRead: alerts.data?.some((a) => !a.read) && <Button kind="second" full busy={read.busy} onClick={() => void read.run()}>Mark all as read</Button>,
  };
}
function Alerts({ onClose }: { onClose: () => void }) {
  const { list, markRead } = useAlerts();
  return <Drawer title="Notifications" onClose={onClose} foot={markRead}>{list}</Drawer>;
}

/* ---- Ask ---- */

function Ask({ onClose }: { onClose: () => void }) {
  const [question, setQuestion] = useState("");
  const [talk, setTalk] = useState<{ question: string; answer: string }[]>([]);
  const ask = useAction(async () => {
    const asked = question.trim();
    if (!asked) return;
    const { answer } = await api.post<{ answer: string }>("/ai/ask", { question: asked });
    setTalk((t) => [...t, { question: asked, answer }]); setQuestion("");
  });
  return (
    <Drawer title="Ask" onClose={onClose} foot={
      <form className="stack g10" onSubmit={ask.submit}><TextField label="Ask about your leave, holidays or pay" value={question} onChange={setQuestion} placeholder="Try “How much leave do I have?”" error={ask.error} maxLength={500} autoFocus />
        <Button type="submit" full busy={ask.busy}>{ask.busy ? "Looking" : "Ask"}</Button></form>}>
      <div className="stack g12" aria-live="polite">{talk.map((t, i) => (
        <div key={i} className="stack g12"><div style={{ padding: 12, borderRadius: 16, background: "var(--brand-soft)", alignSelf: "flex-end", maxWidth: "80%" }}>{t.question}</div>
          <div className="stack g8" style={{ padding: 16, borderRadius: 16, background: "var(--mist)", maxWidth: "90%" }}><span>{t.answer}</span></div></div>
      ))}</div>
      <span className="small muted">Answers only use records you’re allowed to see.</span>
    </Drawer>
  );
}

/* ---- Search anything ---- */

type Found = { id: string; employeeCode: string; fullName: string; designation: string };
function Search({ onClose }: { onClose: () => void }) {
  const { can } = useSession();
  const router = useRouter();
  const [text, setText] = useState("");
  const [active, setActive] = useState(0);
  const wanted = useDebounced(text.trim(), 200);
  const people = useData<{ items: Found[] }>(can("employee.read") && wanted.length > 1 ? `/employees${query({ search: wanted, pageSize: 5 })}` : null);
  const found = wanted.length > 1 ? people.data?.items ?? [] : [];
  const words = text.trim().toLowerCase();
  const pages = navFor(can).flatMap((g) => g.items).filter((i) => !words || i.label.toLowerCase().includes(words) || i.also?.includes(words));
  const rows: { key: string; href: string; person?: Found; icon?: IconName; label: string }[] = [
    ...found.map((p) => ({ key: p.id, href: `/people/${p.id}`, person: p, label: p.fullName })),
    ...(found[0] && can("payroll.read", "salary.write") ? [{ key: "pay", href: `/people/${found[0].id}`, icon: "rupee" as const, label: `Open ${firstName(found[0].fullName)}’s pay and payslips` }] : []),
    ...(found[0] && can("leave.approve") ? [{ key: "leave", href: `/people/${found[0].id}?tab=leave`, icon: "calendar" as const, label: `See ${firstName(found[0].fullName)}’s leave` }] : []),
    ...pages.slice(0, words ? 6 : 8).map((i) => ({ key: i.href, href: i.href, icon: i.icon, label: words ? `Open ${i.label}` : i.label })),
  ];
  const go = (href: string) => { onClose(); router.push(href); };
  const firstAction = rows.findIndex((r) => !r.person);
  return (
    <SearchLayer onClose={onClose}>
      <div className="stack g8" onKeyDown={(e) => {
        if (e.key === "ArrowDown" || e.key === "ArrowUp") { e.preventDefault(); setActive((active + (e.key === "ArrowDown" ? 1 : rows.length - 1)) % Math.max(1, rows.length)); }
        if (e.key === "Enter" && rows[active]) { e.preventDefault(); go(rows[active].href); }
      }}>
        <TextField label="Find a person, payslip or action" icon="search" value={text} onChange={(v) => { setText(v); setActive(0); }} autoFocus autoComplete="off" />
        <ul className="plain stack" aria-label="Results">
          {rows.map((row, i) => (
            <li key={row.key}>{i === 0 && row.person && <div className="small muted" style={{ padding: "4px 12px" }}>People</div>}{i === firstAction && <div className="small muted" style={{ padding: "4px 12px" }}>{words ? "Actions" : "Pages"}</div>}
              <button type="button" className={i === active ? "menu-row on" : "menu-row"} aria-current={i === active || undefined} onClick={() => go(row.href)}>
                {row.person ? <><Avatar name={row.person.fullName} size={36} /><span className="stack"><strong>{row.person.fullName}</strong><span className="small muted">{row.person.employeeCode}, {row.person.designation}</span></span></> : <><Icon name={row.icon!} />{row.label}</>}</button></li>
          ))}
        </ul>
        {!rows.length && <p style={{ padding: 12 }}><strong>Nothing called “{text.trim()}”.</strong> Check the spelling{can("employee.read") ? ", or search by employee code" : ""}.</p>}
      </div>
    </SearchLayer>
  );
}

function SearchLayer({ onClose: close, children }: { onClose: () => void; children: ReactNode }) {
  const ref = useRef<HTMLDialogElement>(null);
  useEffect(() => { const d = ref.current!; if (!d.open) d.showModal(); d.querySelector<HTMLElement>("[data-autofocus]")?.focus(); }, []);
  return (
    <dialog ref={ref} aria-label="Search" className="layer center" onCancel={(e) => { e.preventDefault(); close(); }} onMouseDown={(e) => { if (e.target === e.currentTarget) close(); }}>
      <section style={{ width: "min(600px, 100%)", margin: "4vh auto auto", padding: 12, borderRadius: 16, background: "var(--page)", boxShadow: "var(--popup)" }}>{children}</section>
    </dialog>
  );
}
