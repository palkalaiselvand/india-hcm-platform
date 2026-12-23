"use client";
import { useEffect, useState } from "react";
import { Banner, Button, IconButton, Load, PageHead, State, Table } from "@/components/ui";
import { PayShare, PayslipPaper, deducted, earned, takenOut } from "@/components/pay/payslip";
import { useSession } from "@/lib/session";
import { useData } from "@/lib/hooks";
import { day, inDays, month, rupees, shortDay } from "@/lib/format";
import type { Payslip } from "@/lib/types";

export default function MyPay() {
  const { me } = useSession();
  const slips = useData<Payslip[]>(me.employeeCode ? "/me/payslips" : null);
  if (!me.employeeCode) return <><PageHead title="My pay" /><State icon="rupee" tone="info" title="Your sign-in isn’t linked to an employee record">Payslips belong to a person’s record. Ask HR to link yours.</State></>;
  return <Load from={slips} label="your payslips">{(all) => (all.length ? <Slips all={[...all].sort((a, b) => b.month.localeCompare(a.month))} /> : <NoneYet />)}</Load>;
}

function NoneYet() {
  const home = useData<{ payday: string }>("/home");
  return <><PageHead title="My pay" /><State icon="rupee" title="No payslips yet">{home.data ? `The next payday is ${shortDay(home.data.payday)}, ${inDays(home.data.payday).toLowerCase()}. Your payslip will show up here once it’s shared.` : "Your payslip will show up here once it’s shared."}</State></>;
}

function Slips({ all }: { all: Payslip[] }) {
  const { me } = useSession();
  const [at, setAt] = useState(0);
  const [printing, setPrinting] = useState<Payslip>();
  const slip = all[at];
  useEffect(() => {
    if (!printing) return;
    // The browser offers the page title as the name of the PDF.
    const title = document.title;
    document.title = `Payslip ${printing.label} ${printing.employeeCode}`;
    window.print();
    document.title = title;
    const timer = setTimeout(() => setPrinting(undefined));
    return () => clearTimeout(timer);
  }, [printing]);
  const change = pfChange(all);
  const to = slip.accountEnding ? ` to ${slip.bankName}, ending ${slip.accountEnding}` : "";
  const facts = (rows: [string, number, string?][], total: number, totalName: string) => <dl className="pairs">{rows.map(([name, amount, detail]) => <div key={name}><dt className="stack">{name}{detail && <span className="small muted phone-only">{detail}</span>}</dt><dd>{rupees(amount)}</dd></div>)}<div className="total"><dt>{totalName}</dt><dd>{rupees(total)}</dd></div></dl>;
  return (
    <>
      <div className="phone-only-flex line between g12"><h1 style={{ fontSize: 30 }}>Payslip</h1>
        <div className="line">{at < all.length - 1 && <IconButton icon="back" label={month(all[at + 1].month, false)} onClick={() => setAt(at + 1)} />}<strong aria-live="polite">{month(slip.month, false).slice(0, 3)}</strong>{at > 0 && <IconButton icon="next" label={month(all[at - 1].month, false)} right onClick={() => setAt(at - 1)} />}</div></div>
      <div className="wide-only"><PageHead title={`Your ${month(slip.month, false)} pay`} lead={slip.paidAt ? `Paid on ${day(slip.paidAt)}${to}.` : "Being paid now."}><Button icon="download" onClick={() => setPrinting(slip)}>Download payslip</Button></PageHead></div>
      <div className="row top g24">
        <section className="panel night on-night" style={{ flex: "2 1 320px", gap: 20 }}><div><span style={{ color: "var(--night-text)" }}><span className="phone-only">You received{slip.paidAt && ` on ${day(slip.paidAt)}`}</span><span className="wide-only">You received</span></span><div className="big" style={{ fontSize: 48 }}>{rupees(slip.net)}</div></div><PayShare slip={slip} /></section>
        <section className="grid" style={{ flex: "3 1 420px", minWidth: 0, gridTemplateColumns: "repeat(auto-fit, minmax(min(240px, 100%), 1fr))", gap: "24px 40px" }}>
          <div className="stack g8"><h2 className="h3">What you earned</h2>{facts(earned(slip), slip.gross + slip.reimbursements, "Total")}</div>
          <div className="stack g8"><h2 className="h3">What was taken out</h2>{facts(deducted(slip), takenOut(slip), "Total")}</div>
        </section>
      </div>
      {slip.unpaidDays > 0 && <Banner tone="check" title={`You were paid for ${slip.paidDays} of ${slip.daysInMonth} days`}>{slip.joinedOn?.startsWith(slip.month) ? "You joined part way through the month." : slip.leftOn?.startsWith(slip.month) ? "You left part way through the month." : `${slip.unpaidDays} days were unpaid leave or had no record.`} A full month is {rupees(slip.fullMonthGross)}.</Banner>}
      {change && <Banner tone="info" title={`Why did PF go up in ${month(change.month, false)}?`}>{change.why}</Banner>}
      <div className="phone-only"><Button size={56} full icon="download" onClick={() => setPrinting(slip)}>Download PDF</Button></div>
      {all.length > 1 && <section className="stack g8"><h2>Earlier payslips</h2>
        <Table label="Earlier payslips" rows={all.filter((p) => p.id !== slip.id)} rowKey={(p) => p.id} columns={[
          { head: "Month", width: "30%", cell: (p) => <strong>{p.label}</strong> }, { head: "Earned", right: true, cell: (p) => rupees(p.gross + p.reimbursements) }, { head: "Taken out", right: true, cell: (p) => rupees(takenOut(p)) },
          { head: "You received", right: true, cell: (p) => <strong>{rupees(p.net)}</strong> }, { head: "Actions", hideHead: true, right: true, cell: (p) => <Button kind="quiet" size={44} label={`Download ${p.label}`} onClick={() => setPrinting(p)}>Download</Button> },
        ]} phone={(p) => <><span className="stack grow"><strong>{p.label}</strong><span className="small muted num">{rupees(p.net)}</span></span><Button kind="quiet" size={44} label={`Open ${p.label}`} onClick={() => { setAt(all.indexOf(p)); window.scrollTo(0, 0); }}>Open</Button></>} /></section>}
      {printing && <PayslipPaper slip={printing} company={me.tenant} />}
    </>
  );
}

/** Says why more went to PF, from the figures on the payslips themselves. */
function pfChange(all: Payslip[]) {
  for (let i = 0; i < Math.min(3, all.length - 1); i++) {
    const [now, before] = [all[i], all[i + 1]];
    if (now.pf <= before.pf || now.unpaidDays !== before.unpaidDays) continue;
    const why = now.fullMonthGross !== before.fullMonthGross ? "Your salary changed" : now.taxRuleVersion !== before.taxRuleVersion ? "The PF rules changed" : "";
    if (why) return { month: now.month, why: `${why}, so ${rupees(now.pf)} now goes to your PF each month instead of ${rupees(before.pf)}. Your employer adds the same amount.` };
  }
  return null;
}
