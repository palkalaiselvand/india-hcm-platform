"use client";
import { useEffect, useState } from "react";
import { Gate } from "@/components/gate";
import { SetPassword } from "@/components/set-password";
import { Banner, Button } from "@/components/ui";
import { FormError, TextField } from "@/components/fields";
import { api } from "@/lib/api";
import { useAction, useData, wrong } from "@/lib/hooks";

export default function Reset() {
  const [token, setToken] = useState<string>();
  const [form, setForm] = useState({ tenantSlug: "", email: "" });
  const [sent, setSent] = useState(false);
  const options = useData<{ emailEnabled: boolean }>("/auth/options");
  useEffect(() => {
    void (async () => { setToken(new URLSearchParams(window.location.hash.slice(1)).get("token") ?? ""); setForm((f) => ({ ...f, tenantSlug: localStorage.getItem("hcm_workspace") ?? "" })); })();
  }, []);
  const send = useAction(async () => {
    const missing = { ...(!form.tenantSlug.trim() && { tenantSlug: "Enter your workspace name." }), ...(!form.email.trim() && { email: "Enter your email." }) };
    if (Object.keys(missing).length) throw wrong(missing);
    await api.post("/auth/forgot", form); setSent(true);
  });
  if (token === undefined) return null;
  return (
    <Gate title="It happens" lead="You’ll be back in within a couple of minutes.">
      {token ? <SetPassword token={token} purpose="PasswordReset" /> : <>
        <div className="stack g6"><h1>Reset your password</h1><p className="muted">We’ll email you a link that works for 30 minutes.</p></div>
        {options.data?.emailEnabled === false ? <Banner tone="info" title="Ask your workspace owner for a link">This server doesn’t send email yet. An owner can make you a reset link from Settings, Users and roles.</Banner>
          : sent ? <Banner tone="good" title="Check your inbox">If that email has an account, a link is on its way.</Banner>
            : <form className="stack g24" onSubmit={send.submit} noValidate><div className="stack g16">
              <TextField label="Workspace" value={form.tenantSlug} onChange={(tenantSlug) => setForm({ ...form, tenantSlug })} hint="The name in your invite email" error={send.fields.tenantSlug} autoComplete="organization" />
              <TextField label="Email" type="email" value={form.email} onChange={(email) => setForm({ ...form, email })} placeholder="you@company.in" error={send.fields.email} autoComplete="email" /></div>
              <FormError action={send} fields={["tenantSlug", "email"]} /><Button type="submit" size={56} full busy={send.busy}>{send.busy ? "Sending" : "Email me a link"}</Button></form>}
        <a className="link" href="/login">Back to sign in</a></>}
    </Gate>
  );
}
