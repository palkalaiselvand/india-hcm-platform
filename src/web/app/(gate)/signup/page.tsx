"use client";
import { useState } from "react";
import { Gate } from "@/components/gate";
import { Icon } from "@/components/icon";
import { Button } from "@/components/ui";
import { FormError, SelectField, TextField } from "@/components/fields";
import { api, session, type SignInResult } from "@/lib/api";
import { useAction, wrong } from "@/lib/hooks";
import { PLANS } from "@/lib/plans";

/** The same rule the API uses to turn a company name into a workspace name. */
const workspaceName = (company: string) => company.trim().toLowerCase().replace(/[^\p{L}\p{N}]+/gu, "-").replace(/^-+|-+$/g, "");
const SUGGESTED: Record<string, string> = { "1 to 10": "starter", "More than 200": "enterprise" };

export default function SignUp() {
  const [step, setStep] = useState(1);
  const [form, setForm] = useState({ companyName: "", size: "11 to 50", adminName: "", email: "", password: "" });
  const [plan, setPlan] = useState<string>("growth");
  const set = (key: keyof typeof form) => (value: string) => setForm({ ...form, [key]: value });

  const next = useAction(async () => {
    if (step === 1) {
      if (!form.companyName.trim()) throw wrong({ companyName: "Enter your company name." });
      const asked = new URLSearchParams(window.location.search).get("plan");
      setPlan(PLANS.find((p) => p.id === asked)?.id ?? SUGGESTED[form.size] ?? "growth");
      setStep(2);
    } else if (step === 2) {
      const missing = { ...(!form.adminName.trim() && { adminName: "Enter your name." }), ...(!/^\S+@\S+\.\S+$/.test(form.email.trim()) && { email: "Enter a full email address, like you@company.in." }), ...(form.password.length < 10 && { password: "Use 10 characters or more." }) };
      if (Object.keys(missing).length) throw wrong(missing);
      setStep(3);
    } else {
      try {
        const { companyName, adminName, email, password } = form;
        const result = await api.post<SignInResult>("/tenants/signup", { companyName, adminName, email, password, planId: plan });
        session.save(result);
        localStorage.setItem("hcm_workspace", result.tenant.slug);
        setStep(4);
      } catch (e) {
        const fields = (e as { fields?: Record<string, string> }).fields ?? {};
        if (fields.companyName) setStep(1); else if (Object.keys(fields).length) setStep(2);
        throw e;
      }
    }
  });
  const back = () => { next.clear(); setStep(step - 1); };

  return (
    <Gate title="Three quick questions" lead="No card needed. Nobody gets an email until you invite them.">
      {step < 4 && <div className="stack g12"><span className="semi muted" aria-live="polite">Step {step} of 3</span><div className="steps" style={{ gridTemplateColumns: "repeat(3, 1fr)", gap: 6 }}>{[1, 2, 3].map((n) => <span key={n} className={n <= step ? "piece now" : "piece"} style={{ height: 8 }} />)}</div></div>}
      {step < 4 ? (
        <form className="stack g24" onSubmit={next.submit} noValidate>
          {step === 1 && <><h1>What’s your company called?</h1>
            <TextField label="Company name" value={form.companyName} onChange={set("companyName")} error={next.fields.companyName} hint={workspaceName(form.companyName) ? `Your workspace will be ${workspaceName(form.companyName)}` : "The name on your payslips"} autoComplete="organization" maxLength={120} />
            <SelectField label="How many people work there?" value={form.size} onChange={set("size")} options={["1 to 10", "11 to 50", "51 to 200", "More than 200"]} /></>}
          {step === 2 && <><h1>Now, about you</h1><div className="stack g16">
            <TextField label="Your name" value={form.adminName} onChange={set("adminName")} placeholder="First and last name" error={next.fields.adminName} autoComplete="name" maxLength={120} />
            <TextField label="Work email" type="email" value={form.email} onChange={set("email")} placeholder="you@company.in" error={next.fields.email} autoComplete="email" />
            <TextField label="Password" type="password" value={form.password} onChange={set("password")} hint="10 characters or more" error={next.fields.password} autoComplete="new-password" /></div></>}
          {step === 3 && <><div className="stack g6"><h1>Pick a plan</h1><p className="muted">Prices are for each person, each month. Switch any time.</p></div>
            <fieldset className="stack g10"><legend className="sr">Plan</legend>{PLANS.map(({ id, name, short, price }) => (
              <label key={id} className="choice"><input type="radio" name="plan" checked={plan === id} onChange={() => setPlan(id)} /><span className="stack grow"><strong>{name}</strong><span className="muted" style={{ fontSize: 16 }}>{short}</span></span><strong className="h3 num">₹{price}</strong></label>
            ))}</fieldset></>}
          <FormError action={next} fields={["companyName", "adminName", "email", "password"]} />
          {step === 1 ? <Button type="submit" size={56} full>Continue</Button>
            : <div className="row g10"><Button kind="second" size={56} onClick={back}>Back</Button><Button type="submit" size={56} busy={next.busy}>{step === 2 ? "Continue" : next.busy ? "Creating workspace" : "Create workspace"}</Button></div>}
        </form>
      ) : (
        <div className="stack g24"><span className="leaf" style={{ background: "var(--marigold)", color: "var(--on-marigold)" }}><Icon name="check" size={34} /></span>
          <div className="stack g6"><h1>{form.companyName.trim()} is ready</h1><p className="muted">Add your team next. It takes one CSV file.</p></div>
          <Button href="/people/import" size={56} full>Import your team</Button><Button href="/home" kind="quiet" full>Look around first</Button></div>
      )}
      {step === 1 && <a className="link" href="/login">I already have a workspace</a>}
    </Gate>
  );
}
