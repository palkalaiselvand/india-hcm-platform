"use client";
import Link from "next/link";
import { useSearchParams } from "next/navigation";
import { useState } from "react";
import { Avatar, Button, Load, PageHead, Pages, StatusTag, State, Table, Tag, type Tone } from "@/components/ui";
import { SelectField, TextField } from "@/components/fields";
import { useSession } from "@/lib/session";
import { query } from "@/lib/api";
import { useData, useDebounced } from "@/lib/hooks";
import { list, plural } from "@/lib/format";
import type { HrSummary, ListedEmployee } from "@/lib/types";

const PAYROLL: Record<string, [Tone, string]> = { Ready: ["good", "Ready"], NoSalary: ["problem", "No salary"], NoBankAccount: ["problem", "No bank account"], NoLastDay: ["check", "No last day"], Left: ["grey", "Left"] };
const PayrollTag = ({ value }: { value: string }) => <Tag tone={PAYROLL[value]?.[0] ?? "grey"}>{PAYROLL[value]?.[1] ?? value}</Tag>;
const Where = ({ e }: { e: ListedEmployee }) => (e.onLeave ? <Tag tone="info">On leave</Tag> : <StatusTag status={e.status} />);

export default function People() {
  const { can } = useSession();
  // A link from another page can open the list on one person.
  const [search, setSearch] = useState(useSearchParams().get("search") ?? "");
  const [department, setDepartment] = useState("");
  const [status, setStatus] = useState("");
  const [page, setPage] = useState(1);
  const wanted = useDebounced(search);
  const people = useData<{ items: ListedEmployee[]; total: number; pageSize: number }>(`/employees${query({ search: wanted, department, status, page, pageSize: 20 })}`);
  const summary = useData<HrSummary>("/hr/summary");
  const change = (set: (v: string) => void) => (value: string) => { set(value); setPage(1); };
  const s = summary.data;
  const places = Object.keys(s?.byLocation ?? {});
  const showPayroll = can("payroll.read", "salary.write");
  const filtered = wanted || department || status;

  return (
    <>
      <PageHead title={s ? plural(s.active, "person", "people") : "People"} lead={s && s.active > 0 ? `Across ${plural(Object.keys(s.byDepartment).length, "department")}${places.length ? ` in ${places.length > 3 ? `${places.length} places` : list(places)}` : ""}.` : undefined}>
        {can("employee.write") && <><Button kind="second" icon="upload" href="/people/import">Import</Button><Button icon="plus" href="/people/new">Add person</Button></>}
      </PageHead>
      <div className="row g12" style={{ alignItems: "flex-end" }}>
        <div style={{ flex: "1 1 280px" }}><TextField label="Search" type="search" icon="search" placeholder="Name, code or email" value={search} onChange={change(setSearch)} /></div>
        <div style={{ flex: "0 1 200px" }}><SelectField label="Department" value={department} onChange={change(setDepartment)} placeholder="All departments" options={Object.keys(s?.byDepartment ?? {}).sort()} /></div>
        <div style={{ flex: "0 1 180px" }}><SelectField label="Status" value={status} onChange={change(setStatus)} placeholder="Everyone" options={[["Active", "Active"], ["Probation", "Probation"], ["OnNotice", "On notice"], ["Exited", "Left"]]} /></div>
        <Button kind="soft" icon="people" href="/people/org-chart">Org chart</Button>
      </div>
      <Load from={people} label="people">{({ items, total, pageSize }) => !items.length ? (
        filtered ? <State icon="search" tone="info" title={wanted ? `No one called “${wanted}”` : "No one matches"} action={<Button kind="second" size={44} onClick={() => { setSearch(""); setDepartment(""); setStatus(""); setPage(1); }}>Clear search</Button>}>Check the spelling, or search by employee code.</State>
          : <State icon="people" title="Add your first person" action={can("employee.write") && <Button size={44} href="/people/import">Import people</Button>}>Import a CSV or type them in one at a time.</State>
      ) : (
        <div className="stack g16">
          <Table label="People" rows={items} rowKey={(e) => e.id} columns={[
            { head: "Person", width: "28%", cell: (e) => <span className="line g12"><Avatar name={e.fullName} /><span className="stack"><Link className="name" href={`/people/${e.id}`}>{e.fullName}</Link><span className="small muted">{e.employeeCode}, {e.designation}</span></span></span> },
            { head: "Department", cell: (e) => e.department }, { head: "Location", cell: (e) => e.location || "Not set" }, { head: "Reports to", cell: (e) => e.managerName ?? "Nobody" }, { head: "Status", cell: (e) => <Where e={e} /> },
            ...(showPayroll ? [{ head: "Payroll", cell: (e: ListedEmployee) => e.payroll && <PayrollTag value={e.payroll} /> }] : []),
          ]} phone={(e) => <><span className="line g12 grow"><Avatar name={e.fullName} size={40} /><span className="stack"><Link className="name" href={`/people/${e.id}`}>{e.fullName}</Link><span className="small muted">{e.designation}</span></span></span>{e.payroll && !["Ready", "Left"].includes(e.payroll) ? <PayrollTag value={e.payroll} /> : <Where e={e} />}</>} />
          <Pages page={page} size={pageSize} total={total} onChange={setPage} />
        </div>
      )}</Load>
    </>
  );
}
