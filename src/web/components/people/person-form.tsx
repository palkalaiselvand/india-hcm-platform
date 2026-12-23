"use client";
import { useRouter } from "next/navigation";
import { useState } from "react";
import { Button } from "@/components/ui";
import { DateField, FormError, NameField, PersonField, SelectField, TextField, type PersonOption } from "@/components/fields";
import { useToast } from "@/components/overlays";
import { api } from "@/lib/api";
import { useAction, useData, wrong } from "@/lib/hooks";
import { EMPLOYMENT, type Employee, type EmployeeDetail, type HrSummary, type Named } from "@/lib/types";
import { firstName, todayInIndia } from "@/lib/format";

const FIELDS = ["fullName", "email", "employeeCode", "department", "designation", "location", "joiningDate", "phone", "managerEmployeeCode"];

/** Adding someone, or changing their profile. Their code is set once, because payslips use it. */
export function PersonForm({ person, summary }: { person?: EmployeeDetail; summary: HrSummary }) {
  const router = useRouter();
  const toast = useToast();
  const departments = useData<Named[]>("/departments");
  const locations = useData<Named[]>("/locations");
  const [form, setForm] = useState({
    fullName: person?.fullName ?? "", email: person?.email ?? "", employeeCode: person?.employeeCode ?? summary.nextCode, department: person?.department ?? "", designation: person?.designation ?? "",
    location: person?.location ?? "", joiningDate: person?.joiningDate ?? todayInIndia(), phone: person?.phone ?? "", employmentType: person?.employmentType ?? "FullTime",
  });
  const [manager, setManager] = useState<PersonOption | null>(person?.managerEmployeeCode && person.managerName ? { employeeCode: person.managerEmployeeCode, fullName: person.managerName, designation: "" } : null);
  const set = (key: keyof typeof form) => (value: string) => setForm({ ...form, [key]: value });
  const save = useAction(async () => {
    const missing = { ...(!form.fullName.trim() && { fullName: "Enter their name." }), ...(!form.email.trim() && { email: "Enter their work email." }), ...(!form.department.trim() && { department: "Choose a department." }), ...(!form.designation.trim() && { designation: "Enter their job title." }), ...(!form.joiningDate && { joiningDate: "Enter their first day." }) };
    if (Object.keys(missing).length) throw wrong(missing);
    const body = { ...form, managerEmployeeCode: manager?.employeeCode ?? "" };
    const saved = person ? await api.put<Employee>(`/employees/${person.id}`, body) : await api.post<Employee>("/employees", { ...body, managerEmployeeCode: manager?.employeeCode ?? null });
    toast.saved(person ? "Changes saved" : `${firstName(saved.fullName)} is added. Next, set their pay.`);
    router.push(`/people/${saved.id}`);
  });
  const f = save.fields;
  return (
    <form className="stack g24 measure" onSubmit={save.submit} noValidate>
      <div className="grid cols-2" style={{ gap: 20 }}>
        <TextField label="Full name" value={form.fullName} onChange={set("fullName")} error={f.fullName} placeholder="First and last name" maxLength={120} />
        <TextField label="Work email" type="email" value={form.email} onChange={set("email")} error={f.email} placeholder="name@company.in" />
        <TextField label="Employee code" value={form.employeeCode} onChange={set("employeeCode")} error={f.employeeCode} hint={person ? "Can’t be changed. Payslips use it." : "Shown on payslips"} disabled={!!person} maxLength={30} />
        <TextField label="Phone" type="tel" inputMode="tel" value={form.phone} onChange={set("phone")} error={f.phone} hint="10 digits. You can add this later." />
        <NameField label="Department" value={form.department} onChange={set("department")} names={(departments.data ?? []).map((d) => d.name)} error={f.department} />
        <TextField label="Job title" value={form.designation} onChange={set("designation")} error={f.designation} maxLength={120} />
        <NameField label="Location" value={form.location} onChange={set("location")} names={(locations.data ?? []).map((l) => l.name)} error={f.location} hint="Decides professional tax" />
        <DateField label="First day" value={form.joiningDate} onChange={set("joiningDate")} error={f.joiningDate} hint="Pay starts from this date" />
        <PersonField label="Reports to" value={manager} onChange={setManager} error={f.managerEmployeeCode} exclude={person?.employeeCode} hint="They approve leave and claims" />
        <SelectField label="Type of work" value={form.employmentType} onChange={set("employmentType")} options={EMPLOYMENT} />
      </div>
      <FormError action={save} fields={FIELDS} />
      <div className="row g10"><Button type="submit" busy={save.busy}>{person ? "Save changes" : "Add person"}</Button><Button kind="quiet" href={person ? `/people/${person.id}` : "/people"}>Cancel</Button></div>
    </form>
  );
}
