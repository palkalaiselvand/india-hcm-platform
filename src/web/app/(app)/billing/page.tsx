"use client";
import { useState } from "react";
import { Icon } from "@/components/icon";
import { Banner, Button, Load, PageHead, State, Table, Tag } from "@/components/ui";
import { Confirm, useToast } from "@/components/overlays";
import { useSession } from "@/lib/session";
import { api } from "@/lib/api";
import { useData } from "@/lib/hooks";
import { payWithRazorpay, type Order } from "@/lib/razorpay";
import { fullDay, plural, rupees, shortDay } from "@/lib/format";

type Plan = { id: string; name: string; pricePerEmployeeMonthly: number; features: string[]; minEmployees: number };
type Invoice = { id: string; number: string; planId: string; employeeCount: number; subtotal: number; gst: number; total: number; status: string; issuedOn: string; paidAt: string | null };
type Bills = { subscription: { planId: string; status: string; currentPeriodEnd: string; employeeCount: number } | null; invoices: Invoice[]; people: number; paymentsEnabled: boolean };

export default function Billing() {
  const { me, refresh } = useSession();
  const toast = useToast();
  const plans = useData<Plan[]>("/billing/plans");
  const bills = useData<Bills>("/billing/invoices");
  const [choosing, setChoosing] = useState<Plan>();
  const [paying, setPaying] = useState("");
  const [printing, setPrinting] = useState<Invoice>();
  const sub = bills.data?.subscription;
  const trial = sub?.status === "Trial";
  const current = plans.data?.find((p) => p.id === sub?.planId);
  const verb = (plan: Plan) => (!current ? "Choose" : plan.id === current.id ? "Start" : "Switch to");
  const count = (plan: Plan) => Math.max(bills.data?.people ?? 0, plan.minEmployees);
  const pay = async (invoice: Invoice) => {
    setPaying(invoice.id);
    try { if (await payWithRazorpay(await api.post<Order>(`/billing/invoices/${invoice.id}/pay`), me)) { toast.done("Payment received. The invoice shows as paid in a minute."); setTimeout(() => void bills.reload(), 5000); } }
    catch (e) { toast.failed((e as Error).message); } finally { setPaying(""); }
  };
  const print = (invoice: Invoice) => { setPrinting(invoice); setTimeout(() => window.print(), 50); };
  const status = (i: Invoice) => (i.status === "Paid" ? <Tag tone="teal">Paid</Tag> : <Tag tone="check">To pay</Tag>);
  const act = (i: Invoice) => <span className="line g4 end">{i.status !== "Paid" && bills.data?.paymentsEnabled && <Button size={44} busy={paying === i.id} label={`Pay ${i.number}`} onClick={() => void pay(i)}>Pay now</Button>}<Button kind="quiet" size={44} label={`Download ${i.number}`} onClick={() => print(i)}>Download</Button></span>;
  return (
    <>
      <PageHead title="Billing" lead={bills.data && (!sub || !current ? "Choose a plan to get started." : trial ? `You’re trying ${current.name}. The trial ends on ${fullDay(sub.currentPeriodEnd)}.` : `${current.name} plan for ${plural(sub.employeeCount, "person", "people")}. Renews on ${fullDay(sub.currentPeriodEnd)}.`)} />
      <Load from={plans} label="plans">{(rows) => <ul className="plain grid cols-wide">{rows.map((p) => { const mine = p.id === current?.id; return (
        <li key={p.id} className={mine ? "panel night on-night" : "panel"} style={{ gap: 20 }}><div className="line between g12"><h2>{p.name}</h2>{mine && <Tag tone="check">{trial ? "Your trial" : "Your plan"}</Tag>}</div>
          <div className="stack"><strong className="h1 num">{rupees(p.pricePerEmployeeMonthly)}</strong><span className="muted">a person, each month, plus GST</span><span className="muted">{p.minEmployees > 1 ? `From ${p.minEmployees} people` : "For any size"}</span></div>
          <ul className="plain stack g8 grow">{p.features.map((f) => <li key={f} className="line g8"><Icon name="check" /><span>{f}</span></li>)}</ul>
          {(!mine || trial) && <Button kind={mine ? "marigold" : "second"} full onClick={() => setChoosing(p)}>{verb(p)} {p.name}</Button>}</li>); })}</ul>}</Load>
      <section className="stack g8"><h2>Invoices</h2><Load from={bills} label="invoices">{(b) => <>
        {!b.paymentsEnabled && b.invoices.some((i) => i.status !== "Paid") && <Banner tone="info" title="Paying online isn’t set up on this server">Your invoices stay open. Whoever runs the server can add Razorpay.</Banner>}
        {b.invoices.length ? <Table label="Invoices" rows={[...b.invoices].sort((x, y) => y.number.localeCompare(x.number))} rowKey={(i) => i.id} columns={[
          { head: "Invoice", width: "20%", cell: (i) => <strong>{i.number}</strong> }, { head: "Date", cell: (i) => shortDay(i.issuedOn) }, { head: "People", right: true, cell: (i) => i.employeeCount }, { head: "Amount with GST", right: true, cell: (i) => <strong>{rupees(i.total)}</strong> }, { head: "Status", cell: status }, { head: "Actions", hideHead: true, right: true, width: "24%", cell: act },
        ]} phone={(i) => <><span className="stack grow"><strong>{i.number}</strong><span className="small muted">{shortDay(i.issuedOn)}, {rupees(i.total)}</span></span><span className="line g8">{status(i)}{act(i)}</span></>} />
          : <State icon="receipt" title="No invoices yet">{trial ? "You pay nothing during the trial. Your first invoice comes when you start a plan." : "They’ll show up here."}</State>}</>}</Load></section>
      {choosing && <Confirm title={`${verb(choosing)} ${choosing.name}?`} yes={`${verb(choosing)} ${choosing.name}`} busy="Saving" onClose={() => setChoosing(undefined)} onYes={async () => { await api.post("/billing/subscribe", { planId: choosing.id }); await Promise.all([bills.reload(), refresh()]); toast.done(`You’re on the ${choosing.name} plan`); }}>
        We’ll make an invoice today for {plural(count(choosing), "person", "people")}: <strong>{rupees(choosing.pricePerEmployeeMonthly * count(choosing))}</strong> plus 18% GST for one month.</Confirm>}
      {printing && <Paper invoice={printing} company={me.tenant} plan={plans.data?.find((p) => p.id === printing.planId)?.name ?? printing.planId} />}
    </>
  );
}

function Paper({ invoice, company, plan }: { invoice: Invoice; company: string; plan: string }) {
  return (
    <article className="print-only payslip-paper" aria-hidden="true"><h1>India HCM</h1><p>Invoice {invoice.number}</p>
      <dl className="facts">{([["Billed to", company], ["Date", fullDay(invoice.issuedOn)], ["Plan", plan], ["People", String(invoice.employeeCount)], ["Status", invoice.paidAt ? `Paid on ${fullDay(invoice.paidAt)}` : "To pay"]] as [string, string][]).map(([k, v]) => <div key={k}><dt>{k}</dt><dd>{v}</dd></div>)}</dl>
      <dl className="pairs"><div><dt>{plan} plan for one month</dt><dd>{rupees(invoice.subtotal)}</dd></div><div><dt>GST, 18%</dt><dd>{rupees(invoice.gst)}</dd></div></dl><p className="net"><span>Total</span><strong>{rupees(invoice.total)}</strong></p></article>
  );
}
