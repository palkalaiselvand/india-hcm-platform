"use client";
import Link from "next/link";
import { useState } from "react";
import { Avatar, Banner, Button, Load, PageHead, State } from "@/components/ui";
import { TextField } from "@/components/fields";
import { FormModal, useToast } from "@/components/overlays";
import { PersonField, type PersonOption } from "@/components/fields";
import { useSession } from "@/lib/session";
import { api } from "@/lib/api";
import { useAction, useData } from "@/lib/hooks";
import { plural } from "@/lib/format";

type Node = { id: string; employeeCode: string; fullName: string; designation: string; department: string; reports: Node[] };
const size = (n: Node): number => n.reports.reduce((sum, r) => sum + 1 + size(r), 0);
const all = (n: Node): Node[] => [n, ...n.reports.flatMap(all)];

export default function OrgChart() {
  const { can } = useSession();
  const chart = useData<Node[]>("/org-chart");
  const [search, setSearch] = useState("");
  const [setting, setSetting] = useState(false);
  const toast = useToast();
  const words = search.trim().toLowerCase();
  return (
    <>
      <PageHead title="Org chart" lead="Tap anyone to open their profile." back={["/people", "People"]}>
        <Button kind="second" icon="download" onClick={() => void api.download("/reports/employees.csv", "people.csv").catch((e: Error) => toast.failed(e.message))}>Export</Button>
      </PageHead>
      <div style={{ maxWidth: 420 }}><TextField label="Find someone" type="search" icon="search" placeholder="Name or role" value={search} onChange={setSearch} /></div>
      <Load from={chart} label="the org chart">{(roots) => {
        if (!roots.length) return <State icon="people" title="Add your first person" action={can("employee.write") && <Button size={44} href="/people/import">Import people</Button>}>The chart draws itself from who reports to whom.</State>;
        const top = roots.reduce((a, b) => (size(b) > size(a) ? b : a));
        const loose = roots.filter((r) => r !== top);
        if (words) {
          const hits = roots.flatMap(all).filter((n) => `${n.fullName} ${n.designation} ${n.employeeCode}`.toLowerCase().includes(words));
          return hits.length ? <ul className="plain grid cols-2" style={{ gap: 8 }}>{hits.map((n) => <li key={n.id}><Card node={n} detail={n.designation} /></li>)}</ul>
            : <State icon="search" tone="info" title={`No one called “${search.trim()}”`} action={<Button kind="second" size={44} onClick={() => setSearch("")}>Clear search</Button>}>Check the spelling, or search by role.</State>;
        }
        return (
          <>
            <div className="stack">
              <div style={{ maxWidth: 380 }}><Card node={top} detail={top.designation} night /></div>
              <ul className="plain grid" style={{ gridTemplateColumns: "repeat(auto-fit, minmax(min(280px, 100%), 1fr))", gap: 24 }}>{top.reports.map((r) => <li key={r.id} className="stack"><span className="stem" /><Branch node={r} first /></li>)}</ul>
            </div>
            {loose.length > 0 && <Banner tone="info" title={`${plural(loose.length, "person has", "people have")} no manager set`} action={can("employee.write") && <Button kind="second" size={44} onClick={() => setSetting(true)}>Set managers</Button>}>Only HR and the workspace owner can approve their leave.</Banner>}
            {setting && loose[0] && <SetManager key={loose[0].id} person={loose[0]} left={loose.length} onClose={() => setSetting(false)} onSaved={() => chart.reload()} />}
          </>
        );
      }}</Load>
    </>
  );
}

function Card({ node, detail, night }: { node: Node; detail: string; night?: boolean }) {
  const count = size(node);
  return (
    <Link href={`/people/${node.id}`} className="line g12" style={{ padding: 12, borderRadius: 16, textDecoration: "none", fontWeight: 400, background: night ? "var(--night)" : "var(--mist)", color: night ? "#fff" : "var(--text)" }}>
      <Avatar name={node.fullName} /><span className="stack grow"><strong>{node.fullName}</strong><span className="small" style={{ color: night ? "var(--night-text)" : "var(--muted)" }}>{detail}</span></span>
      {count > 0 && <span className="small strong num" aria-label={`${plural(count, "person", "people")} in their team`}>{count}</span>}
    </Link>
  );
}

function Branch({ node, first }: { node: Node; first?: boolean }) {
  return <><Card node={node} detail={first && node.reports.length ? node.department : node.designation} />{node.reports.length > 0 && <ul className="plain stack g8 twig">{node.reports.map((r) => <li key={r.id} className="stack g8"><Branch node={r} /></li>)}</ul>}</>;
}

function SetManager({ person, left, onClose, onSaved }: { person: Node; left: number; onClose: () => void; onSaved: () => Promise<void> }) {
  const [manager, setManager] = useState<PersonOption | null>(null);
  const save = useAction(async () => {
    if (manager) await api.put(`/employees/${person.id}`, { fullName: person.fullName, managerEmployeeCode: manager.employeeCode, department: person.department, designation: person.designation });
    await onSaved();
    if (left === 1) onClose();
  });
  return (
    <FormModal title={`Who does ${person.fullName} report to?`} onClose={onClose} action={save} submit={left > 1 ? "Save and show the next" : "Save"} busy="Saving" cancel="Done for now" fields={["managerEmployeeCode"]}>
      <PersonField label="Manager" value={manager} onChange={setManager} exclude={person.employeeCode} error={save.fields.managerEmployeeCode} hint={plural(left, "person", "people") + " left"} />
    </FormModal>
  );
}
