"use client";
import { useRouter } from "next/navigation";
import { useEffect, useState } from "react";
import { Button, Skeleton, State } from "./ui";
import { FormError, TextField } from "./fields";
import { api, session, type SignInResult } from "@/lib/api";
import { useAction, wrong } from "@/lib/hooks";
import { firstName } from "@/lib/format";

type LinkInfo = { purpose: string; fullName: string; email: string; tenant: string; tenantSlug: string };

/** Choosing a password from an invitation or a reset link. */
export function SetPassword({ token, purpose }: { token: string; purpose: "Invite" | "PasswordReset" }) {
  const router = useRouter();
  const [info, setInfo] = useState<LinkInfo | null>();
  const [password, setPassword] = useState("");
  useEffect(() => { api.post<LinkInfo>("/auth/link", { token }).then((i) => setInfo(i.purpose === purpose ? i : null), () => setInfo(null)); }, [token, purpose]);
  const save = useAction(async () => {
    if (password.length < 10) throw wrong({ password: "Use 10 characters or more." });
    const result = await api.post<SignInResult | { signIn: true; tenant: { slug: string } }>(purpose === "Invite" ? "/auth/accept-invite" : "/auth/reset", { token, password });
    localStorage.setItem("hcm_workspace", result.tenant.slug);
    if ("signIn" in result) { router.replace("/login"); return; }
    session.save(result);
    router.replace(result.mfaSetupRequired ? "/settings/security" : "/home");
  });
  if (info === undefined) return <Skeleton label="your link" rows={1} />;
  if (!info) return <State icon="clock" tone="check" title="This link has expired" action={<Button href="/login" kind="second" size={44}>Back to sign in</Button>}>It may have been used already. Ask for a new one.</State>;
  return (
    <>
      <div className="stack g6"><h1>{purpose === "Invite" ? `Welcome, ${firstName(info.fullName)}` : "Choose a new password"}</h1>
        <p className="muted break">{purpose === "Invite" ? `Set a password to join ${info.tenant}. You’ll sign in with ${info.email}.` : `For ${info.email} at ${info.tenant}. Other devices will be signed out.`}</p></div>
      <form className="stack g24" onSubmit={save.submit} noValidate>
        <input type="hidden" name="username" value={info.email} autoComplete="username" readOnly />
        <TextField label="Password" type="password" value={password} onChange={setPassword} hint="10 characters or more" error={save.fields.password} autoComplete="new-password" />
        <FormError action={save} fields={["password"]} />
        <Button type="submit" size={56} full busy={save.busy}>{purpose === "Invite" ? "Join the workspace" : "Save and sign in"}</Button>
      </form>
    </>
  );
}
