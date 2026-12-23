"use client";
import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from "react";
import { Icon, type IconName } from "./icon";
import { Button, IconButton, type Tone } from "./ui";
import { FormError } from "./fields";
import { useAction, type Action } from "@/lib/hooks";

/* ---- Modals and side panels. The browser's own dialog keeps focus inside and closes on Esc. ---- */

function Layer({ label, side, onClose, children }: { label: string; side?: boolean; onClose: () => void; children: ReactNode }) {
  const ref = useRef<HTMLDialogElement>(null);
  useEffect(() => {
    const dialog = ref.current!;
    if (!dialog.open) dialog.showModal();
    dialog.querySelector<HTMLElement>("[data-autofocus]")?.focus();
    document.body.style.overflow = "hidden";
    return () => { document.body.style.overflow = ""; };
  }, []);
  // The keyboard way to close is Esc, which the dialog reports as "cancel".
  return (
    <dialog ref={ref} aria-label={label} className={`layer ${side ? "side" : "center"}`} onCancel={(e) => { e.preventDefault(); onClose(); }}
      onMouseDown={(e) => { if (e.target === e.currentTarget) onClose(); }}>{children}</dialog>
  );
}

export function Modal({ title, onClose, children, icon, tone = "check", wide }: { title: string; onClose: () => void; children: ReactNode; icon?: IconName; tone?: Tone; wide?: boolean }) {
  return (
    <Layer label={title} onClose={onClose}>
      <section className={wide ? "modal wide" : "modal"}>
        <div className="line between top g12">{icon ? <span className={`leaf s60 ${tone}`}><Icon name={icon} size={30} /></span> : <h2>{title}</h2>}<IconButton icon="close" label="Close" onClick={onClose} right /></div>
        {icon && <h2>{title}</h2>}
        {children}
      </section>
    </Layer>
  );
}

/** Up to four fields. Anything longer is a page. */
export function FormModal({ title, onClose, action, submit, busy, cancel = "Cancel", fields, children, wide }: { title: string; onClose: () => void; action: Action; submit: string; busy: string; cancel?: string; fields?: string[]; children: ReactNode; wide?: boolean }) {
  return (
    <Modal title={title} onClose={onClose} wide={wide}>
      <form className="stack g16" onSubmit={action.submit} noValidate>
        {children}<FormError action={action} fields={fields} />
        <div className="row end g10"><Button kind="quiet" onClick={onClose}>{cancel}</Button><Button type="submit" busy={action.busy}>{action.busy ? busy : submit}</Button></div>
      </form>
    </Modal>
  );
}

/** Repeats what will happen, with the number. A risky one is solid red and starts on the safe button. */
export function Confirm({ title, children, yes, busy, no = "Not yet", risky, icon, onYes, onClose }: { title: string; children: ReactNode; yes: string; busy: string; no?: string; risky?: boolean; icon?: IconName; onYes: () => Promise<unknown>; onClose: () => void }) {
  const action = useAction(async () => { await onYes(); onClose(); });
  return (
    <Modal title={title} onClose={onClose} icon={risky ? icon ?? "warning" : icon} tone={risky ? "problem" : "check"}>
      <div>{children}</div><FormError action={action} />
      <div className="row end g10"><Button kind={risky ? "second" : "quiet"} onClick={onClose} autoFocus={risky}>{no}</Button><Button kind={risky ? "risky-final" : "main"} busy={action.busy} onClick={() => void action.run()}>{action.busy ? busy : yes}</Button></div>
    </Modal>
  );
}

/** For reading, or a quick job without leaving the page. Slides up from the bottom on a phone. */
export function Drawer({ title, onClose, children, foot }: { title: string; onClose: () => void; children: ReactNode; foot?: ReactNode }) {
  return (
    <Layer label={title} side onClose={onClose}>
      <aside className="drawer"><div className="line between"><h2>{title}</h2><IconButton icon="close" label="Close" onClick={onClose} right /></div>{children}{foot && <div style={{ marginTop: "auto" }}>{foot}</div>}</aside>
    </Layer>
  );
}

/* ---- Actions menu. The risky item is last, in red, after a line. ---- */

export type MenuItem = { label: string; icon: IconName; onClick: () => void; risky?: boolean };
export function Menu({ label, items }: { label: string; items: MenuItem[] }) {
  const [open, setOpen] = useState(false);
  const box = useRef<HTMLSpanElement>(null);
  useEffect(() => {
    if (!open) return;
    box.current?.querySelector<HTMLElement>("[role=menuitem]")?.focus();
    const away = (e: MouseEvent) => { if (!box.current?.contains(e.target as Node)) setOpen(false); };
    document.addEventListener("mousedown", away);
    return () => document.removeEventListener("mousedown", away);
  }, [open]);
  const move = (e: React.KeyboardEvent) => {
    const all = [...(box.current?.querySelectorAll<HTMLElement>("[role=menuitem]") ?? [])];
    const at = all.indexOf(document.activeElement as HTMLElement);
    if (e.key === "Escape") { e.stopPropagation(); setOpen(false); box.current?.querySelector("button")?.focus(); }
    else if (e.key === "ArrowDown" || e.key === "ArrowUp") { e.preventDefault(); all[(at + (e.key === "ArrowDown" ? 1 : all.length - 1)) % all.length]?.focus(); }
  };
  if (!items.length) return null;
  return (
    <span ref={box} style={{ position: "relative", display: "inline-flex" }} onKeyDown={open ? move : undefined}>
      <IconButton icon="more" label={label} right expanded={open} onClick={() => setOpen(!open)} />
      {open && (
        <div role="menu" aria-label={label} className="menu">
          {items.map((item, i) => (
            <span key={item.label}>{item.risky && i > 0 && <hr />}<button type="button" role="menuitem" className={item.risky ? "risky" : undefined} onClick={() => { setOpen(false); item.onClick(); }}><Icon name={item.icon} />{item.label}</button></span>
          ))}
        </div>
      )}
    </span>
  );
}

/* ---- Toasts: quick proof that something worked. Up to three, newest at the bottom. ---- */

type ToastItem = { id: number; text: string; icon: IconName; action?: [string, () => void]; seconds?: number };
export type Toaster = {
  /** Something happened that can be undone. */
  done: (text: string, undo?: () => Promise<unknown>) => void;
  saved: (text?: string) => void;
  /** Stays until it is closed. */
  failed: (text: string, retry?: () => void) => void;
};
const ToastContext = createContext<Toaster | null>(null);
export const useToast = () => useContext(ToastContext)!;

export function Toasts({ children }: { children: ReactNode }) {
  const [items, setItems] = useState<ToastItem[]>([]);
  const next = useRef(1);
  const close = useCallback((id: number) => setItems((all) => all.filter((t) => t.id !== id)), []);
  const add = useCallback((item: Omit<ToastItem, "id">) => { const id = next.current++; setItems((all) => [...all.slice(-2), { ...item, id }]); }, []);
  const toaster = useMemo<Toaster>(() => {
    const failed: Toaster["failed"] = (text, retry) => add({ text, icon: "warning", action: retry && ["Try again", retry] });
    return {
      done: (text, undo) => add({ text, icon: "check", seconds: 6, action: undo && ["Undo", () => { undo().then(() => add({ text: "Undone", icon: "check", seconds: 4 }), (e: Error) => failed(e.message)); }] }),
      saved: (text = "Changes saved") => add({ text, icon: "check", seconds: 4 }),
      failed,
    };
  }, [add]);
  return (
    <ToastContext.Provider value={toaster}>{children}
      <div className="toasts" role="status" aria-live="polite">{items.map((t) => <ToastRow key={t.id} item={t} onClose={() => close(t.id)} />)}</div>
    </ToastContext.Provider>
  );
}

function ToastRow({ item, onClose }: { item: ToastItem; onClose: () => void }) {
  const [paused, setPaused] = useState(false);
  const close = useRef(onClose);
  useEffect(() => { close.current = onClose; });
  useEffect(() => {
    if (!item.seconds || paused) return;
    const timer = setTimeout(() => close.current(), item.seconds * 1000);
    return () => clearTimeout(timer);
  }, [item.seconds, paused]);
  return (
    <div className="toast on-night" onMouseEnter={() => setPaused(true)} onMouseLeave={() => setPaused(false)} onFocus={() => setPaused(true)} onBlur={() => setPaused(false)}>
      <Icon name={item.icon} size={22} /><span className="grow">{item.text}</span>
      {item.action && <Button kind="marigold" size={44} onClick={() => { onClose(); item.action![1](); }}>{item.action[0]}</Button>}
      {(!item.action || !item.seconds) && <button type="button" className="btn icon-only on-dark-quiet" aria-label="Dismiss" onClick={onClose}><Icon name="close" /></button>}
    </div>
  );
}
