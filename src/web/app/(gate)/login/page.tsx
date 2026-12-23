"use client";
import { useRouter } from "next/navigation";
import { useEffect, useRef, useState } from "react";
import { Gate } from "@/components/gate";
import { Button } from "@/components/ui";
import { FormError, TextField, Tick } from "@/components/fields";
import { ApiError, api, session, type SignInResult } from "@/lib/api";
import { useAction, wrong } from "@/lib/hooks";
import { safeNext } from "@/lib/nav";

export default function SignIn() {
  const router = useRouter();
  const [form, setForm] = useState({ tenantSlug: "", email: "", password: "" });
  const [step, setStep] = useState<"password" | "code" | "backup">("password");
  const [code, setCode] = useState("");
  const [trustDevice, setTrust] = useState(false);
  const [sso, setSso] = useState(false);
  const [ssoError, setSsoError] = useState("");
  const enter = (result: SignInResult) => {
    localStorage.setItem("hcm_workspace", result.tenant.slug);
    router.replace(result.mfaSetupRequired ? "/settings/security" : safeNext(window.location.search));
  };

  useEffect(() => {
    const hash = new URLSearchParams(window.location.hash.slice(1));
    const known = new URLSearchParams(window.location.search).get("workspace") ?? localStorage.getItem("hcm_workspace") ?? "";
    void (async () => {
      setForm((f) => ({ ...f, tenantSlug: f.tenantSlug || known }));
      if (hash.size) window.history.replaceState(null, "", window.location.pathname + window.location.search);
      if (hash.get("ssoError")) setSsoError(hash.get("ssoError")!);
      if (hash.get("sso")) {
        try { const result = await api.post<SignInResult>("/auth/sso/exchange", { token: hash.get("sso") }); session.save(result); enter(result); return; }
        catch (e) { setSsoError((e as Error).message); }
      } else if (session.token) { router.replace(safeNext(window.location.search)); return; }
      setSso((await api.get<{ ssoEnabled: boolean }>("/auth/options").catch(() => ({ ssoEnabled: false }))).ssoEnabled);
    })();
    // Runs once: it reads what the address says when the page opens.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const signIn = useAction(async () => {
    const missing = { ...(!form.tenantSlug.trim() && { tenantSlug: "Enter your workspace name." }), ...(!form.email.trim() && { email: "Enter your email." }), ...(!form.password && { password: "Enter your password." }) };
    if (Object.keys(missing).length) throw wrong(missing);
    try {
      enter(await api.signIn({ ...form, tenantSlug: form.tenantSlug.trim().toLowerCase(), ...(step === "password" ? {} : { mfaCode: code.trim(), trustDevice }) }));
    } catch (e) {
      if (e instanceof ApiError && e.data.mfaRequired) {
        if (step === "password") { setStep("code"); return; }
        setCode(""); throw wrong({ code: e.message });
      }
      if (step !== "password") setStep("password");
      throw e;
    }
  });
  const set = (key: keyof typeof form) => (value: string) => setForm({ ...form, [key]: value });
  const back = () => { signIn.clear(); setCode(""); setStep("password"); };

  if (step !== "password") {
    return (
      <Gate title="One more step" lead="You handle people’s pay, so we check it’s really you.">
        <div className="stack g6"><h1>{step === "code" ? "Enter your 6-digit code" : "Enter a backup code"}</h1><p className="muted">{step === "code" ? "Open your authenticator app to find it." : "It’s one of the codes you saved when you set this up. Each one works once."}</p></div>
        <form className="stack g24" onSubmit={signIn.submit} noValidate>
          {step === "code" ? <SixDigits value={code} onChange={setCode} error={signIn.fields.code} /> : <TextField key="backup" label="Backup code" value={code} onChange={setCode} error={signIn.fields.code} autoComplete="one-time-code" />}
          <Tick checked={trustDevice} onChange={setTrust}>Trust this device for 30 days</Tick>
          <FormError action={signIn} fields={["code"]} />
          <Button type="submit" size={56} full busy={signIn.busy}>{signIn.busy ? "Checking" : "Continue"}</Button>
        </form>
        <div className="row between g12"><button type="button" className="link" onClick={() => { signIn.clear(); setCode(""); setStep(step === "code" ? "backup" : "code"); }}>{step === "code" ? "Use a backup code" : "Use your app instead"}</button><button type="button" className="link" onClick={back}>Back to sign in</button></div>
      </Gate>
    );
  }
  return (
    <Gate title="Good to see you" lead="Payslips, leave and approvals are a minute away.">
      <div className="stack g6"><h1>Welcome back</h1><p className="muted">Sign in to your workspace.</p></div>
      <form className="stack g16" onSubmit={signIn.submit} noValidate>
        <TextField label="Workspace" value={form.tenantSlug} onChange={set("tenantSlug")} hint="The name in your invite email" error={signIn.fields.tenantSlug} autoComplete="organization" />
        <TextField label="Email" type="email" value={form.email} onChange={set("email")} placeholder="you@company.in" error={signIn.fields.email} autoComplete="username" />
        <TextField label="Password" type="password" icon="lock" value={form.password} onChange={set("password")} error={signIn.fields.password} autoComplete="current-password" />
        <FormError action={signIn} fields={["tenantSlug", "email", "password"]} />{!signIn.error && ssoError && <p role="alert" className="error">{ssoError}</p>}
        <Button type="submit" size={56} full busy={signIn.busy}>{signIn.busy ? "Signing in" : "Sign in"}</Button>
      </form>
      <div className="row between g12"><a className="link" href="/reset">Forgot password?</a><a className="link" href="/signup">Create a workspace</a></div>
      {sso && <><div className="line g12 muted"><hr className="rule grow" />or<hr className="rule grow" /></div>
        <Button kind="second" icon="key" full onClick={() => { if (form.tenantSlug.trim()) window.location.assign(api.ssoUrl(form.tenantSlug.trim().toLowerCase())); else setSsoError("Enter your workspace first."); }}>Sign in with company account</Button></>}
    </Gate>
  );
}

/** Six boxes that behave like one field: typing moves on, Backspace moves back, and a pasted code fills them all. */
function SixDigits({ value, onChange, error }: { value: string; onChange: (value: string) => void; error?: string }) {
  const boxes = useRef<(HTMLInputElement | null)[]>([]);
  useEffect(() => { if (!value) boxes.current[0]?.focus(); }, [value]);
  const put = (at: number, text: string) => {
    const digits = text.replace(/\D/g, "");
    if (!digits && text) return;
    const next = digits ? (value.slice(0, at) + digits + value.slice(at + digits.length)).slice(0, 6) : value.slice(0, at);
    onChange(next);
    boxes.current[Math.min(5, digits ? at + digits.length : at)]?.focus();
  };
  return (
    <div className="stack g6">
      <div className="digits" role="group" aria-label="6-digit code">{Array.from({ length: 6 }, (_, i) => (
        <input key={i} ref={(el) => { boxes.current[i] = el; }} aria-label={`Digit ${i + 1} of 6`} inputMode="numeric" autoComplete={i === 0 ? "one-time-code" : "off"} value={value[i] ?? ""} aria-invalid={error ? true : undefined}
          onFocus={(e) => e.target.select()} onChange={(e) => { const typed = e.target.value; put(i, value[i] && typed.length === 2 ? typed.replace(value[i], "") : typed); }}
          onKeyDown={(e) => { if (e.key === "Backspace" && !value[i] && i) { e.preventDefault(); onChange(value.slice(0, i - 1)); boxes.current[i - 1]?.focus(); } }}
          onPaste={(e) => { e.preventDefault(); put(0, e.clipboardData.getData("text")); }} />
      ))}</div>
      {error && <p role="alert" className="error">{error}</p>}
    </div>
  );
}
