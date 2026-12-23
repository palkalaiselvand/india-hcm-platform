"use client";
import { useId, useRef, useState, type HTMLInputTypeAttribute, type ReactNode } from "react";
import { Icon, type IconName } from "./icon";
import { Avatar, Button } from "./ui";
import { useData, useDebounced, type Action } from "@/lib/hooks";
import { typedRupees } from "@/lib/format";
import { query } from "@/lib/api";

/** The label stays visible. An error replaces the hint and says how to fix it. */
function Shell({ id, label, hint, error, children }: { id: string; label: string; hint?: ReactNode; error?: string; children: ReactNode }) {
  return (
    <div className="field"><label htmlFor={id}>{label}</label>{children}
      {error ? <span id={`${id}h`} className="error"><Icon name="warning" size={18} />{error}</span> : hint && <span id={`${id}h`} className="hint">{hint}</span>}
    </div>
  );
}

type TextProps = {
  label: string; value: string; onChange: (value: string) => void; hint?: ReactNode; error?: string; type?: HTMLInputTypeAttribute; placeholder?: string;
  autoComplete?: string; icon?: IconName; prefix?: string; suffix?: string; inputMode?: "numeric" | "decimal" | "tel" | "email"; maxLength?: number; min?: string; max?: string; disabled?: boolean; autoFocus?: boolean; upper?: boolean;
};
export function TextField({ label, value, onChange, hint, error, type = "text", icon, prefix, suffix, upper, autoFocus, ...input }: TextProps) {
  const id = useId();
  return (
    <Shell id={id} label={label} hint={hint} error={error}>
      <div className={error ? "box wrong" : "box"}>
        {icon && <span className="muted line"><Icon name={icon} /></span>}{prefix && <span className="muted semi">{prefix}</span>}
        <input id={id} type={type} value={value} onChange={(e) => onChange(upper ? e.target.value.toUpperCase() : e.target.value)} aria-invalid={error ? true : undefined}
          aria-describedby={error || hint ? `${id}h` : undefined} data-autofocus={autoFocus || undefined} {...input} />
        {suffix && <span className="muted">{suffix}</span>}
      </div>
    </Shell>
  );
}

/** Rupees in Indian grouping as they are typed. */
export const MoneyField = (props: Omit<TextProps, "type" | "prefix" | "inputMode">) =>
  <TextField {...props} prefix="₹" inputMode="decimal" onChange={(v) => props.onChange(typedRupees(v))} />;
export const DateField = (props: Omit<TextProps, "type">) => <TextField {...props} type="date" />;

export function TextArea({ label, value, onChange, hint, error, placeholder, maxLength = 500 }: Pick<TextProps, "label" | "value" | "onChange" | "hint" | "error" | "placeholder" | "maxLength">) {
  const id = useId();
  return (
    <Shell id={id} label={label} hint={hint} error={error}>
      <div className={error ? "box wrong" : "box"}><textarea id={id} rows={3} value={value} maxLength={maxLength} placeholder={placeholder} aria-invalid={error ? true : undefined}
        aria-describedby={error || hint ? `${id}h` : undefined} onChange={(e) => onChange(e.target.value)} /></div>
    </Shell>
  );
}

export function SelectField({ label, value, onChange, options, hint, error, placeholder, disabled }: {
  label: string; value: string; onChange: (value: string) => void; options: readonly (string | readonly [string, string])[]; hint?: ReactNode; error?: string; placeholder?: string; disabled?: boolean;
}) {
  const id = useId();
  return (
    <Shell id={id} label={label} hint={hint} error={error}>
      <div className={error ? "select wrong" : "select"}>
        <select id={id} value={value} disabled={disabled} aria-invalid={error ? true : undefined} aria-describedby={error || hint ? `${id}h` : undefined} onChange={(e) => onChange(e.target.value)}>
          {placeholder !== undefined && <option value="">{placeholder}</option>}
          {options.map((o) => { const [key, text] = typeof o === "string" ? [o, o] : o; return <option key={key} value={key}>{text}</option>; })}
        </select><Icon name="down" />
      </div>
    </Shell>
  );
}

/** For fewer than five choices, show them all. */
export function RadioField<T extends string>({ label, value, onChange, options, inline }: { label: string; value: T; onChange: (value: T) => void; options: readonly (readonly [T, string])[]; inline?: boolean }) {
  const name = useId();
  return (
    <fieldset className="field"><legend>{label}</legend><div className={inline ? "row g20" : "stack"}>
      {options.map(([key, text]) => <label key={key} className="tick"><input type="radio" name={name} checked={value === key} onChange={() => onChange(key)} /><span>{text}</span></label>)}
    </div></fieldset>
  );
}

/** A tick waits for Save. A switch works straight away. */
export function Tick({ checked, onChange, children, disabled }: { checked: boolean; onChange: (checked: boolean) => void; children: ReactNode; disabled?: boolean }) {
  return <label className="tick"><input type="checkbox" checked={checked} disabled={disabled} onChange={(e) => onChange(e.target.checked)} /><span>{children}</span></label>;
}
export function Switch({ label, hint, checked, onChange, disabled }: { label: string; hint?: ReactNode; checked: boolean; onChange: (checked: boolean) => void; disabled?: boolean }) {
  return (
    <div className="line between g16"><div className="stack"><span className="semi">{label}</span>{hint && <span className="small muted">{hint}</span>}</div>
      <button type="button" role="switch" className="switch" aria-checked={checked} aria-label={label} disabled={disabled} onClick={() => onChange(!checked)}><span><span /></span></button></div>
  );
}

/** Anything the API refused that does not belong to a field on this form. */
export function FormError({ action, fields = [] }: { action: Action; fields?: string[] }) {
  const other = action.error ?? Object.entries(action.fields).find(([key]) => !fields.includes(key))?.[1];
  return other ? <p role="alert" className="error"><Icon name="warning" size={18} />{other}</p> : null;
}

/* ---- People are chosen by name, never by typing a code. ---- */

export type PersonOption = { employeeCode: string; fullName: string; designation: string };

export function PersonField({ label, value, onChange, hint, error, exclude }: { label: string; value: PersonOption | null; onChange: (person: PersonOption | null) => void; hint?: ReactNode; error?: string; exclude?: string }) {
  const id = useId();
  const [text, setText] = useState("");
  const [open, setOpen] = useState(false);
  const [active, setActive] = useState(0);
  const input = useRef<HTMLInputElement>(null);
  const search = useDebounced(text.trim());
  const found = useData<{ items: (PersonOption & { status: string })[] }>(open ? `/employees${query({ search, pageSize: 8 })}` : null);
  // The list can be older than the text for a moment. Only people who match what is typed now can be chosen, or Enter would pick the wrong one.
  const typed = text.trim().toLowerCase();
  const options = (found.data?.items ?? []).filter((p) => p.status !== "Exited" && p.employeeCode !== exclude && (search.toLowerCase() === typed && !found.loading || `${p.fullName} ${p.employeeCode}`.toLowerCase().includes(typed)));
  const choose = (person: PersonOption) => { onChange(person); setText(""); setOpen(false); };

  if (value) {
    return (
      <div className="field"><span className="label">{label}</span>
        <div className={error ? "box wrong" : "box"}><Avatar name={value.fullName} size={32} /><span className="grow">{value.fullName}<span className="small muted">, {value.designation || value.employeeCode}</span></span>
          <Button kind="quiet" size={44} label={`Change ${label.toLowerCase()}`} onClick={() => { onChange(null); setTimeout(() => input.current?.focus()); }}>Change</Button></div>
        {error && <span className="error"><Icon name="warning" size={18} />{error}</span>}
      </div>
    );
  }
  return (
    <Shell id={id} label={label} hint={hint} error={error}>
      <div style={{ position: "relative" }} onBlur={(e) => { if (!e.currentTarget.contains(e.relatedTarget)) setOpen(false); }}>
        <div className={error ? "box wrong" : "box"}><span className="muted line"><Icon name="search" /></span>
          <input ref={input} id={id} type="text" role="combobox" autoComplete="off" placeholder="Start typing a name" value={text} aria-expanded={open} aria-controls={`${id}l`} aria-autocomplete="list"
            aria-activedescendant={open && options[active] ? `${id}-${active}` : undefined} aria-invalid={error ? true : undefined} aria-describedby={error || hint ? `${id}h` : undefined}
            onFocus={() => setOpen(true)} onChange={(e) => { setText(e.target.value); setActive(0); setOpen(true); }}
            onKeyDown={(e) => {
              if (e.key === "ArrowDown") { e.preventDefault(); setOpen(true); setActive((active + 1) % Math.max(1, options.length)); }
              else if (e.key === "ArrowUp") { e.preventDefault(); setActive((active - 1 + options.length) % Math.max(1, options.length)); }
              else if (e.key === "Enter" && open && options[active]) { e.preventDefault(); choose(options[active]); }
              else if (e.key === "Escape" && open) { e.stopPropagation(); setOpen(false); }
            }} /></div>
        {open && (
          <ul className="options" role="listbox" id={`${id}l`} aria-label={label}>
            {options.map((p, i) => (
              <li key={p.employeeCode} id={`${id}-${i}`} role="option" aria-selected={i === active} className={i === active ? "menu-row on" : "menu-row"} style={{ minHeight: 56 }}
                onMouseDown={(e) => { e.preventDefault(); choose(p); }}><Avatar name={p.fullName} size={36} /><span className="stack"><strong>{p.fullName}</strong><span className="small muted">{p.employeeCode}{p.designation && `, ${p.designation}`}</span></span></li>
            ))}
            {!options.length && <li className="menu-row muted" role="option" aria-selected={false} aria-disabled>{found.data && !found.loading && search.toLowerCase() === typed ? `No one called “${search}”` : "Looking"}</li>}
          </ul>
        )}
      </div>
    </Shell>
  );
}

/** An existing name, or a new one typed in. Used for departments and places. */
export function NameField({ label, value, onChange, names, error, hint }: { label: string; value: string; onChange: (value: string) => void; names: string[]; error?: string; hint?: ReactNode }) {
  const [adding, setAdding] = useState(false);
  if (adding || !names.length) return <TextField label={label} value={value} onChange={onChange} error={error} hint={names.length ? <button type="button" className="link" onClick={() => { setAdding(false); onChange(""); }}>Choose from the list</button> : hint} maxLength={80} />;
  return <SelectField label={label} value={value} placeholder="Choose" options={[...names, ["+new", "Add a new one"]]} error={error} hint={hint} onChange={(v) => { if (v === "+new") { setAdding(true); onChange(""); } else onChange(v); }} />;
}
