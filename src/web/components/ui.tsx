"use client";
import Link from "next/link";
import { useEffect, useId, useState, type ReactNode } from "react";
import { Icon, type IconName } from "./icon";
import { useTitle, type Loaded } from "@/lib/hooks";

/* ---- Buttons. One main button per screen; labels say what happens. ---- */

type ButtonKind = "main" | "second" | "soft" | "quiet" | "marigold" | "night" | "risky" | "risky-final" | "on-dark-quiet";
export type ButtonProps = {
  children: ReactNode; kind?: ButtonKind; size?: 44 | 48 | 56; icon?: IconName; after?: IconName; busy?: boolean; disabled?: boolean; full?: boolean;
  href?: string; onClick?: () => void; type?: "button" | "submit"; form?: string; describedBy?: string; label?: string; autoFocus?: boolean;
};

export function Button({ children, kind = "main", size = 48, icon, after, busy, disabled, full, href, onClick, type = "button", form, describedBy, label, autoFocus }: ButtonProps) {
  const className = `btn ${kind} s${size}${full ? " full" : ""}`;
  const content = <>{busy ? <Icon name="working" className="spin" /> : icon && <Icon name={icon} />}<span>{children}</span>{after && <Icon name={after} />}</>;
  if (href && !disabled) {
    return href.startsWith("/") ? <Link className={className} href={href} aria-label={label}>{content}</Link> : <a className={className} href={href} aria-label={label}>{content}</a>;
  }
  // A working button keeps its size and focus, and ignores more presses.
  return (
    <button className={className} type={busy ? "button" : type} form={form} disabled={disabled} aria-busy={busy || undefined} aria-label={label}
      aria-describedby={describedBy} onClick={busy ? undefined : onClick} data-autofocus={autoFocus || undefined}>{content}</button>
  );
}

/** An icon alone needs a spoken label and a tooltip. */
export function IconButton({ icon, label, kind = "quiet", onClick, right, expanded, size = 22 }: { icon: IconName; label: string; kind?: ButtonKind; onClick: () => void; right?: boolean; expanded?: boolean; size?: number }) {
  return (
    <span className={right ? "tip right" : "tip"}>
      <button type="button" className={`btn icon-only ${kind}`} aria-label={label} aria-expanded={expanded} onClick={onClick}><Icon name={icon} size={size} /></button>
      <span className="tip-text" aria-hidden="true">{label}</span>
    </span>
  );
}

export function Switcher<T extends string>({ label, value, options, onChange }: { label: string; value: T; options: readonly (readonly [T, string, number?])[]; onChange: (value: T) => void }) {
  return (
    <div role="group" aria-label={label} className="switcher">
      {options.map(([key, text, count]) => (
        <button key={key} type="button" aria-pressed={key === value} onClick={() => onChange(key)}>{text}{count !== undefined && <span className="num">{count}</span>}</button>
      ))}
    </div>
  );
}

/* ---- Tags, avatars and progress. Always a word or number, never colour alone. ---- */

export type Tone = "good" | "check" | "problem" | "info" | "violet" | "teal" | "grey" | "pink";
export function Tag({ tone, children, icon }: { tone: Tone; children: ReactNode; icon?: IconName }) {
  return <span className={`tag ${tone}`}>{icon && <Icon name={icon} size={16} />}{children}</span>;
}

const STATUS: Record<string, [Tone, string]> = {
  Active: ["good", "Active"], Probation: ["violet", "Probation"], OnNotice: ["check", "On notice"], Exited: ["grey", "Left"], OnLeave: ["info", "On leave"],
  Pending: ["check", "Waiting"], Approved: ["good", "Approved"], Rejected: ["problem", "Declined"], Cancelled: ["grey", "Cancelled"], Withdrawn: ["grey", "Withdrawn"],
  Paid: ["teal", "Paid"], Invited: ["check", "Invited"], Disabled: ["grey", "No access"], Verified: ["good", "Checked"], PendingVerification: ["check", "To check"],
};
export function StatusTag({ status, words }: { status: string; words?: Record<string, string> }) {
  const [tone, text] = STATUS[status] ?? ["grey", status];
  return <Tag tone={tone}>{words?.[status] ?? text}</Tag>;
}

const AVATARS = ["info", "teal", "violet", "amber", "pink", "good"];
/** A leaf shape, so people stand out from buttons. The colour comes from the name. */
export function Avatar({ name, size = 44 }: { name: string; size?: number }) {
  const words = name.trim().split(/\s+/);
  const initials = ((words[0]?.[0] ?? "?") + (words.length > 1 ? words[words.length - 1][0] : "")).toUpperCase();
  const colour = AVATARS[[...name].reduce((sum, c) => sum + c.charCodeAt(0), 0) % AVATARS.length];
  return (
    <span aria-hidden="true" className={`avatar ${colour}`} style={{ width: size, height: size, fontSize: Math.round(size * 0.38), borderRadius: `50% 50% 50% ${Math.round(size / 7)}px` }}>{initials}</span>
  );
}

export function Person({ name, detail, size = 40, href }: { name: string; detail?: ReactNode; size?: number; href?: string }) {
  return (
    <span className="line g12"><Avatar name={name} size={size} />
      <span className="stack">{href ? <Link className="strong break" href={href}>{name}</Link> : <strong className="break">{name}</strong>}{detail && <span className="small muted break">{detail}</span>}</span>
    </span>
  );
}

export function Progress({ percent, label, after }: { percent: number; label: string; after?: string }) {
  const value = Math.max(0, Math.min(100, Math.round(percent)));
  return (
    <div className="stack g6">
      <span className="line between g12"><strong className="semi">{label}</strong><span className="muted num">{after ?? `${value}%`}</span></span>
      <div className="bar" role="progressbar" aria-label={label} aria-valuenow={value} aria-valuemin={0} aria-valuemax={100}><span style={{ width: `${value}%` }} /></div>
    </div>
  );
}

/** Done steps are the brand colour, the current one marigold. */
export function Steps({ steps, current, label = "Steps" }: { steps: string[]; current: number; label?: string }) {
  return (
    <ol className="steps" aria-label={label} style={{ gridTemplateColumns: `repeat(${steps.length}, minmax(0, 1fr))` }}>
      {steps.map((text, i) => {
        const n = i + 1;
        return <li key={text} aria-current={n === current ? "step" : undefined}><span className={`piece${n < current ? " done" : n === current ? " now" : ""}`} /><span>{n}. {text}{n < current && <span className="sr">, done</span>}</span></li>;
      })}
    </ol>
  );
}

/* ---- Page parts ---- */

export function PageHead({ title, lead, children, back }: { title: string; lead?: ReactNode; children?: ReactNode; back?: [string, string] }) {
  useTitle(title);
  return (
    <header className="page-head">
      <div className="words">
        {back && <Link className="link" href={back[0]}><Icon name="back" size={18} />{back[1]}</Link>}
        <h1>{title}</h1>{lead && <p className="lead">{lead}</p>}
      </div>
      {children && <div className="row g10 no-print">{children}</div>}
    </header>
  );
}

export function Banner({ tone, title, children, action, icon, whole }: { tone: "info" | "good" | "check" | "problem" | "night"; title: string; children?: ReactNode; action?: ReactNode; icon?: IconName; whole?: boolean }) {
  const name = icon ?? ({ info: "info", good: "check", check: "warning", problem: "warning", night: "info" } as const)[tone];
  return (
    <div role="status" className={`banner ${tone}${whole ? " app-banner" : ""}`}>
      <span className={tone === "night" ? "" : `${tone}`} style={{ background: "none", display: "inline-flex" }}><Icon name={name} size={24} /></span>
      <div className="grow-260"><strong>{title}</strong>{children && <div>{children}</div>}</div>
      {action}
    </div>
  );
}

export function Chip({ icon, tone = "teal" }: { icon: IconName; tone?: Tone }) {
  return <span className={`chip ${tone}`}><Icon name={icon} size={22} /></span>;
}

/* ---- Empty, loading and error states. Every list and page needs all of them. ---- */

/** With `page` it stands in for the whole page, so its title becomes the page heading. */
export function State({ icon, tone = "teal", title, children, action, page }: { icon: IconName; tone?: Tone; title: string; children?: ReactNode; action?: ReactNode; page?: boolean }) {
  const Heading = page ? "h1" : "strong";
  useTitle(page ? title : undefined);
  return (
    <div className="state"><span className={`leaf ${tone}`}><Icon name={icon} size={34} /></span><Heading className="h3 wide">{title}</Heading>{children && <span className="say">{children}</span>}{action}</div>
  );
}

/** Matches the shape of what is coming, and only shows after half a second. */
export function Skeleton({ label, rows = 3 }: { label: string; rows?: number }) {
  const [show, setShow] = useState(false);
  useEffect(() => { const timer = setTimeout(() => setShow(true), 500); return () => clearTimeout(timer); }, []);
  const widths = [[42, 26], [34, 30], [48, 22]];
  return (
    <div role="status" aria-label={`Loading ${label}`} className={show ? "skeleton" : ""} style={{ minHeight: 160 }}>
      {show && Array.from({ length: rows }, (_, i) => (
        <div key={i} className="line g12"><span className="bone" style={{ width: 44, height: 44, borderRadius: "50% 50% 50% 6px" }} />
          <span className="stack g8 grow"><span className="bone" style={{ width: `${widths[i % 3][0]}%`, height: 16 }} /><span className="bone" style={{ width: `${widths[i % 3][1]}%`, height: 12 }} /></span></div>
      ))}
    </div>
  );
}

export function Load<T>({ from, label, rows, children }: { from: Loaded<T>; label: string; rows?: number; children: (data: T) => ReactNode }) {
  if (from.error && (from.data === undefined || from.error.status === 403)) {
    if (from.error.status === 403) return <NoAccess />;
    if (from.error.status === 404) return <State icon="search" tone="info" title="We couldn’t find that">It may have been removed.</State>;
    if (from.error.offline) {
      return <State icon="plug" tone="check" title="You’re offline" action={<Button kind="second" size={44} onClick={() => void from.reload()}>Try again</Button>}>{from.error.message}</State>;
    }
    return <State icon="warning" tone="problem" title="This page didn’t load" action={<Button size={44} onClick={() => void from.reload()}>Try again</Button>}>{from.error.message}</State>;
  }
  return from.data === undefined ? <Skeleton label={label} rows={rows} /> : <>{children(from.data)}</>;
}

export function NoAccess({ title = "This page is private", children, page }: { title?: string; children?: ReactNode; page?: boolean }) {
  return <State page={page} icon="lock" tone="violet" title={title}>{children ?? "Your role doesn’t include this. Ask your workspace owner if you need it."}</State>;
}

/* ---- Tables ---- */

export type Column<T> = { head: string; cell: (row: T) => ReactNode; right?: boolean; width?: string; hideHead?: boolean };
/** Names left, numbers right, actions last. On a phone each row becomes a list item: `phone` says what it shows. */
export function Table<T>({ rows, columns, rowKey, phone, label, foot }: { rows: T[]; columns: Column<T>[]; rowKey: (row: T) => string; phone: (row: T) => ReactNode; label: string; foot?: ReactNode }) {
  return (
    <>
      <div className="table-wrap"><table className="table stacks" aria-label={label}>
        <thead><tr>{columns.map((c) => <th key={c.head} scope="col" className={c.right ? "r" : undefined} style={{ width: c.width }}>{c.hideHead ? <span className="sr">{c.head}</span> : c.head}</th>)}</tr></thead>
        <tbody>{rows.map((row) => <tr key={rowKey(row)}>{columns.map((c, i) => i === 0 ? <th key={c.head} scope="row">{c.cell(row)}</th> : <td key={c.head} className={c.right ? "r" : undefined}>{c.cell(row)}</td>)}</tr>)}</tbody>
        {foot && <tfoot>{foot}</tfoot>}
      </table></div>
      <ul className="stacked" aria-label={label}>{rows.map((row) => <li key={rowKey(row)}>{phone(row)}</li>)}</ul>
    </>
  );
}

export function Pages({ page, size, total, onChange, noun = "" }: { page: number; size: number; total: number; onChange: (page: number) => void; noun?: string }) {
  const last = Math.max(1, Math.ceil(total / size));
  if (total === 0) return null;
  const near = [...new Set([1, page - 1, page, page + 1, last])].filter((n) => n >= 1 && n <= last).sort((a, b) => a - b);
  return (
    <nav aria-label="Pages" className="row between g12">
      <span className="muted">{(page - 1) * size + 1} to {Math.min(total, page * size)} of {total.toLocaleString("en-IN")}{noun && ` ${noun}`}</span>
      {last > 1 && (
        <div className="line g4">
          {page > 1 && <IconButton icon="back" label="Previous page" onClick={() => onChange(page - 1)} />}
          {near.map((n, i) => (
            <span key={n} className="line g4">{i > 0 && n - near[i - 1] > 1 && <span className="muted">…</span>}
              <button type="button" className={`btn icon-only ${n === page ? "night" : "quiet"}`} aria-label={`Page ${n}`} aria-current={n === page ? "page" : undefined} onClick={() => onChange(n)}>{n}</button></span>
          ))}
          {page < last && <IconButton icon="next" label="Next page" onClick={() => onChange(page + 1)} right />}
        </div>
      )}
    </nav>
  );
}

/** "About" button with a little more detail and at most one link. */
export function About({ label, title, children }: { label: string; title: string; children: ReactNode }) {
  const [open, setOpen] = useState(false);
  const id = useId();
  useEffect(() => {
    if (!open) return;
    const close = (e: Event) => { if (!(e instanceof KeyboardEvent) || e.key === "Escape") setOpen(false); };
    document.addEventListener("click", close); document.addEventListener("keydown", close);
    return () => { document.removeEventListener("click", close); document.removeEventListener("keydown", close); };
  }, [open]);
  return (
    <span style={{ position: "relative", display: "inline-flex" }}>
      <button type="button" className="btn icon-only quiet" aria-label={label} aria-expanded={open} aria-controls={id} onClick={(e) => { e.stopPropagation(); setOpen(!open); }}><Icon name="info" /></button>
      {open && <span id={id} className="popover" style={{ top: "calc(100% + 6px)", right: 0 }}><strong className="item">{title}</strong><span>{children}</span></span>}
    </span>
  );
}
