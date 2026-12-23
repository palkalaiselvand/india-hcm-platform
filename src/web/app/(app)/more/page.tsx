"use client";
import Link from "next/link";
import { useEffect, useState } from "react";
import { Avatar, Button } from "@/components/ui";
import { Switch } from "@/components/fields";
import { Icon, type IconName } from "@/components/icon";
import { themes, useSession } from "@/lib/session";
import { useData } from "@/lib/hooks";
import { PHONE_NAV, navFor } from "@/lib/nav";
import { plural } from "@/lib/format";
import { papersToAdd } from "@/lib/documents";
import type { Asset, Goal, PayDetails, PersonDocument } from "@/lib/types";

type Profile = { employee: { designation: string; phone: string } | null; regime: string | null };

/** Everything that does not fit in the bottom menu on a phone. */
export default function More() {
  const { me, can, signOut } = useSession();
  const [dark, setDark] = useState(false);
  useEffect(() => { const timer = setTimeout(() => setDark(themes.dark)); return () => clearTimeout(timer); }, []);
  const mine = (path: string) => (me.employeeCode ? path : null);
  const profile = useData<Profile>(mine("/me/profile"));
  const pay = useData<PayDetails>(mine("/me/pay-details"));
  const documents = useData<PersonDocument[]>(mine("/me/documents"));
  const goals = useData<Goal[]>(mine("/me/goals"));
  const assets = useData<Asset[]>(mine("/me/assets"));
  const toAdd = documents.data && pay.data && papersToAdd(documents.data, pay.data).length;
  const goal = goals.data?.[0];
  const own: [string, string, IconName, string | undefined][] = me.employeeCode ? [
    ["My details", "/more/details", "person", "Job, manager and contact"],
    ["Bank and tax", "/more/details#pay", "card", pay.data && [pay.data.hasBankAccount ? `Ending ${pay.data.accountEnding}` : "Bank account missing", profile.data?.regime && `${profile.data.regime.toLowerCase()} regime`].filter(Boolean).join(", ")],
    ["Documents", "/documents", "document", toAdd === undefined ? undefined : toAdd ? `${toAdd} to add` : "Nothing to add"],
    ["Goals", "/goals", "target", goals.data && (goal ? `${goals.data.length} at ${Math.round(goals.data.reduce((s, g) => s + g.progress, 0) / goals.data.length)}%` : "None yet")],
    ["My stuff", "/assets", "laptop", assets.data && (assets.data.length ? assets.data.length === 1 ? assets.data[0].name : plural(assets.data.length, "thing") : "Nothing yet")],
  ] : [];
  const shown = new Set([...own.map((o) => o[1]), ...PHONE_NAV.map((n) => n.href), "/my-pay"]);
  const rest = navFor(can).flatMap((g) => g.items).filter((i) => !shown.has(i.href));
  const row = (label: string, href: string, icon: IconName, detail?: string) => (
    <li key={label}><Link href={href} className="line g12 grow plain-link"><span className="chip" style={{ background: "var(--mist)", color: "var(--link)" }}><Icon name={icon} size={24} /></span><span className="stack grow"><strong>{label}</strong>{detail && <span className="small muted">{detail}</span>}</span><span className="muted line"><Icon name="next" /></span></Link></li>
  );
  return (
    <>
      <header className="line g16"><Avatar name={me.fullName} size={72} /><div className="stack"><h1 style={{ fontSize: 28 }}>{me.fullName}</h1><span className="muted">{[profile.data?.employee?.designation || me.roleLabel, me.employeeCode].filter(Boolean).join(", ")}</span></div></header>
      {own.length > 0 && <ul className="lines tight">{own.map(([label, href, icon, detail]) => row(label, href, icon, detail))}</ul>}
      {rest.length > 0 && <section className="stack g8">{own.length > 0 && <h2 className="h3">{can("employee.read") ? "Your work" : "Everything else"}</h2>}<ul className="lines tight">{rest.map((i) => row(i.label, i.href, i.icon))}</ul></section>}
      <section className="panel" style={{ gap: 8, padding: 16 }}><Switch label="Dark mode" checked={dark} onChange={(on) => { themes.set(on); setDark(on); }} /></section>
      <Button kind="second" full onClick={() => void signOut()}>Sign out</Button>
    </>
  );
}
