"use client";
import { useEffect, useState } from "react";
import { Gate } from "@/components/gate";
import { SetPassword } from "@/components/set-password";

/** Where an invitation link lands. */
export default function Welcome() {
  const [token, setToken] = useState<string>();
  useEffect(() => { void (async () => setToken(new URLSearchParams(window.location.hash.slice(1)).get("token") ?? ""))(); }, []);
  if (token === undefined) return null;
  return <Gate title="Good to have you" lead="Payslips, leave and approvals are a minute away."><SetPassword token={token} purpose="Invite" /></Gate>;
}
