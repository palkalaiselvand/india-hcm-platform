"use client";
import { Banner, Load, PageHead } from "@/components/ui";
import { PayDetailsPanel } from "@/components/people/pay-details";
import { useSession } from "@/lib/session";
import { useData } from "@/lib/hooks";
import { fullDay } from "@/lib/format";
import { EMPLOYMENT, type Employee, type PayDetails } from "@/lib/types";

type Profile = { fullName: string; email: string; employeeCode: string | null; employee: Employee | null; managerName: string | null; regime: string | null };

export default function MyDetails() {
  const { me } = useSession();
  const profile = useData<Profile>("/me/profile");
  const pay = useData<PayDetails>(me.employeeCode ? "/me/pay-details" : null);
  return (
    <>
      <PageHead title="My details" lead="HR keeps your job details. Bank and tax numbers are yours to add." back={["/more", "More"]} />
      <div className="row top g40">
        <section className="wide-col stack g4"><h2>Job and contact</h2>
          <Load from={profile} label="your details">{(p) => {
            const e = p.employee;
            const rows: [string, string][] = [["Name", p.fullName], ["Work email", p.email], ...(e ? [["Employee code", e.employeeCode], ["Job title", e.designation], ["Department", e.department], ["Reports to", p.managerName ?? ""], ["Place", e.location], ["Phone", e.phone], ["Joined", fullDay(e.joiningDate)], ["Employment", EMPLOYMENT.find(([k]) => k === e.employmentType)?.[1] ?? e.employmentType]] as [string, string][] : [])];
            return <><dl className="pairs">{rows.map(([name, value]) => <div key={name}><dt className="muted">{name}</dt><dd>{value || <span className="muted" style={{ fontWeight: 400 }}>Not added</span>}</dd></div>)}</dl><p className="small muted">Something wrong? Ask HR to correct it.</p></>;
          }}</Load></section>
        <div className="side-col stack g16" id="pay">
          {me.employeeCode ? <Load from={pay} label="your pay details">{(p) => <><PayDetailsPanel details={p} savePath="/me/pay-details" canEdit onChanged={pay.reload} />{profile.data?.regime && <p className="small muted">You are on the {profile.data.regime.toLowerCase()} tax regime. Payroll can change it at the start of a tax year.</p>}</>}</Load>
            : <Banner tone="info" title="Your sign-in isn’t linked to an employee record">Bank and tax details belong to a person’s record.</Banner>}
        </div>
      </div>
    </>
  );
}
