"use client";
import { useState } from "react";
import { Button, Load, PageHead, Person, State, StatusTag, Switcher, Table } from "@/components/ui";
import { Icon } from "@/components/icon";
import { SelectField } from "@/components/fields";
import { Confirm, useToast } from "@/components/overlays";
import { CLAIM_TYPES, ClaimModal } from "@/components/expense-form";
import { useSession } from "@/lib/session";
import { api } from "@/lib/api";
import { useAction, useData } from "@/lib/hooks";
import { firstName, month, plural, rupees, shortDay } from "@/lib/format";
import type { Claim } from "@/lib/types";

type Claims = { items: Claim[]; pendingTotal: number; approvedTotal: number; paidThisYear: number };

export default function Expenses() {
  const { me, can } = useSession();
  const toast = useToast();
  const wide = can("employee.read");
  const [whose, setWhose] = useState<"all" | "mine">(wide ? "all" : "mine");
  const [status, setStatus] = useState("");
  const [type, setType] = useState("");
  const [filtering, setFiltering] = useState(false);
  const [adding, setAdding] = useState(false);
  const [cancelling, setCancelling] = useState<Claim>();
  const all = whose === "all";
  const claims = useData<Claims>(all ? "/expenses" : "/me/expenses");
  const download = useAction(async () => { try { await api.download("/reports/expenses.csv", "expenses.csv"); toast.saved("Expenses downloaded"); } catch (e) { toast.failed((e as Error).message); } });
  const filters = [status, type].filter(Boolean).length;
  const status_ = (c: Claim) => <span className="stack g4" style={{ alignItems: "flex-start" }}><StatusTag status={c.status} />{c.paidMonth && <span className="small muted">With {month(c.paidMonth, false)}</span>}{c.decisionNote && <span className="small muted break">“{c.decisionNote}”</span>}</span>;
  const undo = (c: Claim) => !all && c.status === "Pending" && <Button kind="quiet" size={44} label={`Cancel ${c.description || c.category}, ${rupees(c.amount)}`} onClick={() => setCancelling(c)}>Cancel</Button>;

  return (
    <>
      <PageHead title="Expenses" lead="Approved claims are paid with the next salary.">
        {me.employeeCode && <><span className="wide-only"><Button icon="receipt" onClick={() => setAdding(true)}>New claim</Button></span><span className="phone-only full"><Button size={56} full icon="receipt" href="/expenses/new">New claim</Button></span></>}
      </PageHead>
      <Load from={claims} label="expenses">{(d) => {
        const rows = d.items.filter((c) => (!status || c.status === status) && (!type || c.category === type)).sort((a, b) => b.expenseDate.localeCompare(a.expenseDate));
        return (
          <>
            <dl className="grid cols-3">{([["Waiting for a decision", d.pendingTotal, "check"], ["Approved, paid next payday", d.approvedTotal, "teal"], ["Paid this year", d.paidThisYear, ""]] as const).map(([name, amount, tone]) => <div key={name} className={`panel ${tone}`} style={{ gap: 4, padding: 20 }}><dt>{name}</dt><dd className="big" style={{ fontSize: 32 }}>{rupees(amount)}</dd></div>)}</dl>
            <section className="stack g16">
              <div className="row between g12">
                {wide && me.employeeCode ? <Switcher label="Whose claims" value={whose} onChange={setWhose} options={[["all", can("employee.write") ? "Everyone" : "My team"], ["mine", "My claims"]]} /> : <span />}
                <div className="row g10"><Button kind="second" size={44} icon="filter" onClick={() => setFiltering(!filtering)}>{filters ? `Filter (${filters})` : "Filter"}</Button>{all && <Button kind="second" size={44} icon="download" busy={download.busy} onClick={() => void download.run()}>Export</Button>}</div>
              </div>
              {filtering && <div className="grid cols-3 panel" style={{ padding: 16 }}><SelectField label="Status" value={status} onChange={setStatus} placeholder="Any" options={[["Pending", "Waiting"], ["Approved", "Approved"], ["Paid", "Paid"], ["Rejected", "Declined"], ["Cancelled", "Cancelled"]]} /><SelectField label="Type" value={type} onChange={setType} placeholder="Any" options={CLAIM_TYPES} /></div>}
              {rows.length ? <Table label={all ? "Claims" : "Your claims"} rows={rows} rowKey={(c) => c.id} columns={[
                ...(all ? [{ head: "Person", width: "28%", cell: (c: Claim) => <Person name={c.employeeName ?? c.employeeCode} detail={c.department} /> }] : []),
                { head: "Claim", width: all ? "28%" : "40%", cell: (c) => c.description || c.category }, { head: "Date", cell: (c) => shortDay(c.expenseDate) }, { head: "Type", cell: (c) => c.category },
                { head: "Amount", right: true, cell: (c) => <strong>{rupees(c.amount)}</strong> }, { head: "Status", cell: status_ }, ...(all ? [] : [{ head: "Actions", hideHead: true, right: true, cell: undo }]),
              ]} phone={(c) => <><span className="stack grow"><strong>{c.description || c.category}</strong><span className="small muted num">{all && `${firstName(c.employeeName ?? c.employeeCode)}, `}{shortDay(c.expenseDate)}, {rupees(c.amount)}</span></span><span className="line g8">{status_(c)}{undo(c)}</span></>} />
                : d.items.length ? <State icon="search" tone="info" title="No claims match" action={<Button kind="second" size={44} onClick={() => { setStatus(""); setType(""); }}>Clear filters</Button>}>Try a different status or type.</State>
                  : <State icon="receipt" title={all ? "No claims yet" : "You haven’t claimed anything yet"}>{all ? "Claims people send will show up here." : "Send a claim when you pay for something for work."}</State>}
              {all && d.pendingTotal > 0 && can("leave.approve") && <p className="row g8"><Icon name="info" /><span>{plural(d.items.filter((c) => c.status === "Pending").length, "claim")} waiting.</span><Button kind="quiet" size={44} after="next" href="/approvals">Decide in Approvals</Button></p>}
            </section>
          </>
        );
      }}</Load>
      {adding && <ClaimModal onClose={() => setAdding(false)} onSent={() => { setAdding(false); toast.done("Claim sent"); setWhose("mine"); void claims.reload(); }} />}
      {cancelling && <Confirm title="Cancel this claim?" yes="Cancel claim" busy="Cancelling" no="Keep it" onClose={() => setCancelling(undefined)} onYes={async () => { await api.post(`/me/expenses/${cancelling.id}/cancel`); await claims.reload(); }}>{cancelling.description || cancelling.category}, {rupees(cancelling.amount)}. You can send it again later.</Confirm>}
    </>
  );
}
