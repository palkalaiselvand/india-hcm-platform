"use client";
import { useParams } from "next/navigation";
import { PersonForm } from "@/components/people/person-form";
import { Load, PageHead } from "@/components/ui";
import { useData } from "@/lib/hooks";
import type { EmployeeDetail, HrSummary } from "@/lib/types";

export default function EditPerson() {
  const { id } = useParams<{ id: string }>();
  const person = useData<EmployeeDetail>(`/employees/${id}`);
  const summary = useData<HrSummary>("/hr/summary");
  return (
    <><PageHead title={person.data ? `Edit ${person.data.fullName}` : "Edit details"} back={[`/people/${id}`, "Back to profile"]} />
      <Load from={person} label="details">{(p) => summary.data ? <PersonForm person={p} summary={summary.data} /> : null}</Load></>
  );
}
