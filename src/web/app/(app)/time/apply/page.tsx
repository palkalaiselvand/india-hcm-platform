"use client";
import { useRouter } from "next/navigation";
import { useState } from "react";
import { Icon } from "@/components/icon";
import { Button, Load, PageHead } from "@/components/ui";
import { LeaveForm } from "@/components/time/leave-form";
import { useData } from "@/lib/hooks";
import { firstName } from "@/lib/format";
import type { Balance } from "@/lib/types";

export default function ApplyForLeave() {
  const router = useRouter();
  const balances = useData<Balance[]>("/me/leave/balance");
  const profile = useData<{ managerName: string | null }>("/me/profile");
  const [sent, setSent] = useState(false);
  const approver = profile.data?.managerName ?? null;
  if (sent) {
    return (
      <div className="stack g20" style={{ alignItems: "center", textAlign: "center", paddingTop: 96 }}>
        <span className="leaf" style={{ width: 96, height: 96, borderRadius: "50% 50% 50% 14px", background: "var(--marigold)", color: "var(--on-marigold)" }}><Icon name="check" size={44} /></span>
        <h1 style={{ fontSize: 30 }}>Sent to {approver ? firstName(approver) : "HR"}</h1><p className="muted">We’ll let you know when they decide.</p>
        <Button size={56} onClick={() => router.push("/time")}>Done</Button>
      </div>
    );
  }
  return <><PageHead title="Apply for leave" back={["/time", "Time and leave"]} /><Load from={balances} label="your leave">{(b) => <LeaveForm phone balances={b} approver={approver} onSent={() => setSent(true)} />}</Load></>;
}
