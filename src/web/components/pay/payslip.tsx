import { fullDay, minus, rupees } from "@/lib/format";
import type { Payslip } from "@/lib/types";

export const takenOut = (p: Payslip) => p.pf + p.esi + p.professionalTax + p.tds;
export const earned = (p: Payslip): [string, number][] => [["Basic", p.basic], ["House rent allowance", p.hra], ["Allowances", p.allowances], ...(p.reimbursements ? [["Claims paid back", p.reimbursements] as [string, number]] : [])];
export const deducted = (p: Payslip): [string, number, string][] => [
  ["Provident fund", p.pf, "Your savings, matched by your employer"], ["Income tax", p.tds, p.tds ? `${p.regime} regime` : "Nothing due at your income"], ["Professional tax", p.professionalTax, p.state],
  ...(p.esi ? [["ESI", p.esi, "Health cover"] as [string, number, string]] : []),
];

/** Where the money went, in three colours with words beside them. */
export function PayShare({ slip }: { slip: Payslip }) {
  const total = slip.net + takenOut(slip);
  const parts: [string, number, string][] = [["In your bank", slip.net, "var(--marigold)"], ["Income tax", slip.tds, "#7fc8be"], ["PF and other deductions", takenOut(slip) - slip.tds, "#fff"]];
  const shown = parts.filter(([, amount]) => amount > 0);
  return (
    <><div className="split" style={{ height: 20 }} aria-hidden="true">{shown.map(([name, amount, colour]) => <span key={name} style={{ flex: amount, background: colour, borderRadius: 6 }} />)}</div>
      <ul className="plain stack g8">{shown.map(([name, amount, colour]) => <li key={name} className="line g10"><span className="key" style={{ background: colour }} /><span className="grow">{name}</span><strong className="num">{Math.round((amount / total) * 100)}%</strong></li>)}</ul></>
  );
}

/** What prints, or is saved as a PDF from the print window. Hidden on screen. */
export function PayslipPaper({ slip, company }: { slip: Payslip; company: string }) {
  const facts: [string, string][] = [
    ["Employee", `${slip.employeeName}, ${slip.employeeCode}`], ["Job", [slip.designation, slip.department].filter(Boolean).join(", ")], ["Paid days", `${slip.paidDays} of ${slip.daysInMonth}`],
    ["Bank account", slip.accountEnding ? `${slip.bankName}, ending ${slip.accountEnding}` : "Not added"], ["PAN", slip.panEnding ? `Ending ${slip.panEnding}` : "Not added"], ["UAN", slip.uanEnding ? `Ending ${slip.uanEnding}` : "Not added"],
    ["Paid on", slip.paidAt ? fullDay(slip.paidAt) : "Not paid yet"], ["Tax", `${slip.regime} regime, ${slip.state}`],
  ];
  return (
    <article className="print-only payslip-paper" aria-hidden="true">
      <h1>{company}</h1><p>Payslip for {slip.label}</p>
      <dl className="facts">{facts.map(([name, value]) => <div key={name}><dt>{name}</dt><dd>{value}</dd></div>)}</dl>
      <div className="two"><section><h2>Earned</h2><dl className="pairs">{earned(slip).map(([name, amount]) => <div key={name}><dt>{name}</dt><dd>{rupees(amount)}</dd></div>)}<div className="total"><dt>Total</dt><dd>{rupees(slip.gross + slip.reimbursements)}</dd></div></dl></section>
        <section><h2>Taken out</h2><dl className="pairs">{deducted(slip).map(([name, amount]) => <div key={name}><dt>{name}</dt><dd>{minus(amount)}</dd></div>)}<div className="total"><dt>Total</dt><dd>{minus(takenOut(slip))}</dd></div></dl></section></div>
      <p className="net"><span>You received</span><strong>{rupees(slip.net)}</strong></p>
      <p className="fine">The employer also paid {rupees(slip.employerPf)} into the provident fund{slip.employerEsi > 0 && ` and ${rupees(slip.employerEsi)} into ESI`}. This payslip was made by computer and needs no signature.</p>
    </article>
  );
}
