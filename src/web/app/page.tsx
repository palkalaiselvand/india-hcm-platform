"use client";
import Link from "next/link";
import { useRouter } from "next/navigation";
import { useEffect } from "react";
import { Avatar, Button, Tag, type Tone } from "@/components/ui";
import { Icon, Logo, type IconName } from "@/components/icon";
import { session } from "@/lib/api";
import { rupees } from "@/lib/format";
import { PLANS } from "@/lib/plans";

const FEATURES: [string, string, IconName, Tone][] = [
  ["Payroll in five steps", "Lock attendance, review what changed, approve, pay, share payslips.", "rupee", "teal"],
  ["Tax rules that stay current", "PF, ESI, professional tax and TDS are data, so a change takes effect on its date.", "scales", "check"],
  ["Leave in three taps", "People apply on their phone. Managers see who else is away first.", "calendar", "info"],
  ["Two people for every payout", "Nobody can approve a payroll they prepared.", "shield", "violet"],
  ["Joiners ready on day one", "Papers, laptop and buddy sorted before they walk in.", "joiner", "pink"],
  ["Works with your tools", "Download the bank file, PF return and payroll journal, or read your data through the API.", "plug", "good"],
];
const EXAMPLE: [string, string][] = [["Earned", "₹1,00,000"], ["Provident fund", "−₹3,000"], ["Professional tax", "−₹200"], ["Income tax", "₹0"]];

export default function Landing() {
  const router = useRouter();
  useEffect(() => { if (session.token) router.replace("/home"); }, [router]);
  const help = process.env.NEXT_PUBLIC_SUPPORT_EMAIL;
  const brand = <span className="line g12"><Logo large /><strong className="h3 wide">India HCM</strong></span>;
  return (
    <div className="landing">
      <div className="hero on-night"><div>
        <header className="row between g16">{brand}<nav aria-label="Main" className="row g8"><a href="#features">Features</a><a href="#pricing">Pricing</a><Button kind="marigold" size={44} href="/login">Sign in</Button></nav></header>
        <section aria-label="Introduction" className="row between g40"><div className="stack g24" style={{ flex: "3 1 440px" }}><h1>Payday, without the panic</h1><p style={{ fontSize: 20, maxWidth: 540, color: "#d6e7e3" }}>Leave, attendance, salaries and Indian payroll taxes in one place. Your team sees every rupee, on their phone.</p>
          <div className="row g12"><Button kind="marigold" size={56} href="/signup">Create your workspace</Button></div><span style={{ color: "#b4cfca" }}>Free to set up. No card needed.</span></div>
          <div className="line" style={{ flex: "2 1 320px", justifyContent: "center" }}><div role="img" aria-label="Example payslip: Asha Raman received ₹96,800 for November 2026" className="panel full" style={{ maxWidth: 420, background: "#fff", color: "#12211f" }}>
            <div className="line between g12"><div className="line g12"><Avatar name="Asha Raman" size={48} /><div className="stack"><strong>Asha Raman</strong><span className="small" style={{ color: "#4f625e" }}>November 2026</span></div></div><Tag tone="good" icon="check">Paid</Tag></div>
            <div><span style={{ color: "#4f625e" }}>You received</span><div className="big" style={{ fontSize: 44 }}>₹96,800</div></div>
            <div className="stack">{EXAMPLE.map(([name, amount]) => <div key={name} className="line between" style={{ padding: "10px 0", borderTop: "1px solid #d9e4e1" }}><span>{name}</span><strong className="semi num">{amount}</strong></div>)}</div></div></div></section>
      </div></div>
      <main>
        <section id="features" className="stack g24"><h2>Built for how India pays people</h2><ul className="plain grid cols-wide">{FEATURES.map(([title, text, icon, tone]) => <li key={title} className={`panel ${tone}`} style={{ gap: 12 }}><span className="line" style={{ color: `var(--on-${tone})` }}><Icon name={icon} size={28} /></span><strong className="h3">{title}</strong><span>{text}</span></li>)}</ul></section>
        <section id="pricing" className="stack g24"><h2>Simple prices</h2><ul className="plain grid" style={{ gridTemplateColumns: "repeat(auto-fit, minmax(min(280px, 100%), 1fr))" }}>{PLANS.map((p) => { const middle = p.id === "growth"; return (
          <li key={p.id} className={middle ? "panel night on-night" : "panel"}><h3 style={{ fontSize: 24 }}>{p.name}</h3><div><strong className="big" style={{ fontSize: 44 }}>{rupees(p.price)}</strong><div className="muted">a person, each month, plus GST</div></div><span className="grow">{p.about}</span><Button kind={middle ? "marigold" : "second"} href={`/signup?plan=${p.id}`}>Start with {p.name}</Button></li>); })}</ul></section>
        <section className="panel check row between g24" style={{ flexDirection: "row", padding: 40 }}><h2 style={{ fontSize: 32, maxWidth: 640 }}>Import your team today and preview a payslip in minutes</h2><Button kind="night" size={56} href="/signup">Create your workspace</Button></section>
      </main>
      <footer><div className="row between g16">{brand}<div className="row g16">{help && <a href={`mailto:${help}`}>Help</a>}<Link href="/login">Sign in</Link></div></div></footer>
    </div>
  );
}
