import { Modal } from "@/components/overlays";
import { Table } from "@/components/ui";
import { fullDay, plural, rupees, signed } from "@/lib/format";
import type { RulePreview } from "@/lib/types";

/** What a change does, before anyone approves it. */
export function Impact({ preview, starts }: { preview?: RulePreview; starts: string }) {
  const each = preview && preview.affected ? preview.totalChange / preview.affected : 0;
  const facts: [string, string][] = [["People affected", preview ? String(preview.affected) : "…"], ["Change in take-home", preview ? (preview.affected === 0 ? "None" : preview.affected === 1 || preview.sample.every((s) => s.after - s.before === each) ? `${rupees(each)} each` : `${rupees(preview.totalChange)} in all`) : "…"], ["Starts", starts ? fullDay(starts) : "Not chosen"]];
  return <dl className="grid" style={{ gridTemplateColumns: "repeat(auto-fit, minmax(min(200px, 100%), 1fr))", gap: 12 }}>{facts.map(([name, value]) => <div key={name} className="stack" style={{ padding: 16, borderRadius: 16, background: "var(--page)" }}><dt>{name}</dt><dd className="num strong" style={{ fontSize: 24 }}>{value}</dd></div>)}</dl>;
}

export function Sample({ preview, onClose }: { preview: RulePreview; onClose: () => void }) {
  return (
    <Modal title={preview.affected ? `Take-home for ${plural(preview.sample.length, "person", "people")}` : "Nobody’s pay changes"} onClose={onClose} wide>
      {preview.affected ? <Table label="Take-home before and after" rows={preview.sample} rowKey={(r) => r.employeeCode} columns={[
        { head: "Person", cell: (r) => <strong>{r.name}</strong> }, { head: "Now", right: true, cell: (r) => rupees(r.before) }, { head: "After", right: true, cell: (r) => rupees(r.after) }, { head: "Change", right: true, cell: (r) => signed(r.after - r.before) },
      ]} phone={(r) => <><strong className="grow">{r.name}</strong><span className="num">{rupees(r.before)} to {rupees(r.after)}</span></>} /> : <p>With today’s salaries, take-home stays the same for everyone.</p>}
      {preview.affected > preview.sample.length && <p className="muted">And {plural(preview.affected - preview.sample.length, "other")}.</p>}
    </Modal>
  );
}
