"use client";
import { useSearchParams } from "next/navigation";
import { useState } from "react";
import { Avatar, Button, Chip, Load, PageHead, State, Switcher } from "@/components/ui";
import { Icon, type IconName } from "@/components/icon";
import { FormError, TextField } from "@/components/fields";
import { useFrame } from "@/components/shell";
import { useToast } from "@/components/overlays";
import { api } from "@/lib/api";
import { useAction, useData } from "@/lib/hooks";
import { firstName } from "@/lib/format";

type Item = { id: string; kind: string; name: string; employeeCode: string | null; title: string; short: string; reason: string; requestedAt: string | null; urgent: boolean; facts: { label: string; value: string }[] };
type Kind = "all" | "Leave" | "Expense" | "Attendance" | "Pay";
const isPay = (i: Item) => !["Leave", "Expense", "Attendance"].includes(i.kind);
const PATHS: Record<string, string> = { Leave: "/leave/", Expense: "/expenses/", Attendance: "/attendance/regularize/" };
const pathOf = (i: Item) => `${PATHS[i.kind] ?? "/changes/"}${i.id}`;
const PAY_ICONS: Record<string, IconName> = { Payroll: "rupee", TaxRules: "scales", PayDetails: "card", Salary: "rupee" };
const Face = ({ item, size }: { item: Item; size: number }) => (item.employeeCode ? <Avatar name={item.name} size={size} /> : <Chip icon={PAY_ICONS[item.kind] ?? "rupee"} />);

export default function Approvals() {
  const asked = useSearchParams().get("id");
  const list = useData<{ items: Item[] }>("/approvals");
  const { recount } = useFrame();
  const [kind, setKind] = useState<Kind>("all");
  const [picked, setPicked] = useState<string | null>(asked);
  const [showList, setShowList] = useState(false);
  // Decided requests stay in the list until the page is left, so a decision can be undone.
  const [decided, setDecided] = useState<Record<string, "Approved" | "Rejected">>({});
  const [kept, setKept] = useState<Item[]>([]);

  const fresh = list.data?.items ?? [];
  const items = [...fresh, ...kept.filter((k) => !fresh.some((f) => f.id === k.id))];
  const waiting = items.filter((i) => !decided[i.id]);
  const shown = items.filter((i) => kind === "all" || (kind === "Pay" ? isPay(i) : i.kind === kind));
  const current = shown.find((i) => i.id === picked) ?? shown.find((i) => !decided[i.id]) ?? shown[0];
  const options: (readonly [Kind, string])[] = [["all", "All"], ["Leave", "Leave"], ["Expense", "Expenses"], ["Attendance", "Attendance"], ...(items.some(isPay) ? [["Pay", "Pay"] as const] : [])];

  const settle = (item: Item, decision?: "Approved" | "Rejected") => {
    setPicked(item.id);
    setKept((k) => (k.some((x) => x.id === item.id) ? k : [...k, item]));
    setDecided((d) => { const next = { ...d }; if (decision) next[item.id] = decision; else delete next[item.id]; return next; });
    recount();
  };
  const next = waiting.find((i) => i.id !== current?.id);
  return (
    <>
      <PageHead title={list.data ? (waiting.length === 0 ? "All caught up" : waiting.length === 1 ? "1 request to decide" : `${waiting.length} requests to decide`) : "Approvals"} lead="Everything waiting for you, in one place." />
      <Load from={list} label="requests">{() => !items.length ? <State icon="check" tone="good" title="All caught up">New requests will show up here.</State> : (
        <>
          <Switcher label="Request type" value={kind} options={options} onChange={(k) => { setKind(k); setPicked(null); }} />
          {!shown.length || !current ? <State icon="check" tone="good" title="Nothing here">There are no requests of this type.</State> : (
            <>
              <div className="phone-only-flex line between"><span className="muted">{shown.indexOf(current) + 1} of {shown.length}</span><button type="button" className="link" onClick={() => setShowList(!showList)}>{showList ? "Back to the request" : "See all"}</button></div>
              <div className="row top g24">
                <section aria-label="Requests" className={`stack g4 grow-list${showList ? "" : " wide-only-flex"}`}>
                  {shown.map((i) => (
                    <button key={i.id} type="button" className="pick" aria-pressed={i === current} onClick={() => { setPicked(i.id); setShowList(false); }}><Face item={i} size={44} />
                      <span className="stack grow"><strong>{i.name}</strong><span className="muted" style={{ fontSize: 16 }}>{i.title}</span></span>
                      <span className="stack" style={{ textAlign: "right" }}><strong className="num">{i.short}</strong><span className="small semi" style={{ color: decided[i.id] === "Approved" ? "var(--on-good)" : decided[i.id] ? "var(--danger)" : i.urgent ? "var(--on-check)" : "var(--muted)" }}>{decided[i.id] === "Approved" ? "Approved" : decided[i.id] ? "Declined" : i.urgent ? "Answer today" : "Waiting"}</span></span></button>
                  ))}
                </section>
                <section aria-label="Request details" aria-live="polite" className={`panel detail${showList ? " wide-only-flex" : ""}`}>
                  <Detail key={current.id} item={current} decision={decided[current.id]} onDecide={(d) => settle(current, d)} onNext={next && (() => setPicked(next.id))} />
                </section>
              </div>
            </>
          )}
        </>
      )}</Load>
    </>
  );
}

function Detail({ item, decision, onDecide, onNext }: { item: Item; decision?: "Approved" | "Rejected"; onDecide: (decision?: "Approved" | "Rejected") => void; onNext?: () => void }) {
  const toast = useToast();
  const [note, setNote] = useState("");
  const [choice, setChoice] = useState<"Approved" | "Rejected">("Approved");
  const who = item.employeeCode ? firstName(item.name) : item.facts.find((f) => f.label === "Asked by")?.value.split(" ")[0] ?? "They";
  const decide = async (value: "Approved" | "Rejected") => { await api.post(`${pathOf(item)}/decision`, { decision: value, note: note.trim() || null }); onDecide(value); };
  const approve = useAction(async () => { setChoice("Approved"); await decide("Approved"); });
  const decline = useAction(async () => { setChoice("Rejected"); await decide("Rejected"); });
  const undo = useAction(async () => { try { await api.post(`${pathOf(item)}/reopen`); onDecide(undefined); } catch (e) { toast.failed((e as Error).message); } });
  const canUndo = item.kind === "Leave" || item.kind === "Expense";
  const problem = choice === "Approved" ? approve : decline;
  return (
    <div className="stack g20">
      <div className="line g16"><Face item={item} size={64} /><div className="stack"><h2>{item.name}</h2><span className="muted">{item.title}</span></div></div>
      {item.reason && <p className="note">{item.reason}</p>}
      <dl className="pairs">{item.facts.map((f) => <div key={f.label}><dt className="muted">{f.label}</dt><dd>{f.value}</dd></div>)}</dl>
      {item.kind === "Payroll" ? <div className="row g10"><Button href={`/payroll/${item.id}`}>Review payroll</Button></div> : decision ? (
        <div role="status" className="panel night on-night line between" style={{ flexDirection: "row", flexWrap: "wrap", padding: 16, borderRadius: 16, gap: 12 }}><span className="line g10 semi"><Icon name="check" />{decision === "Approved" ? "Approved" : "Declined"}. {who} has been told.</span>
          <span className="row g8">{canUndo && <Button kind="marigold" size={44} busy={undo.busy} onClick={() => void undo.run()}>Undo</Button>}{onNext && <Button kind="on-dark-quiet" size={44} onClick={onNext}>Next request</Button>}</span></div>
      ) : (
        <div className="stack g12">
          <TextField label="Add a note (optional)" value={note} onChange={setNote} placeholder={`Only ${who} will see this`} maxLength={300} />
          <FormError action={problem} />
          <div className="decide"><Button icon="check" busy={approve.busy} disabled={decline.busy} onClick={() => void approve.run()}>{approve.busy ? "Approving" : "Approve"}</Button><Button kind="risky" busy={decline.busy} disabled={approve.busy} onClick={() => void decline.run()}>{decline.busy ? "Declining" : "Decline"}</Button></div>
        </div>
      )}
    </div>
  );
}
