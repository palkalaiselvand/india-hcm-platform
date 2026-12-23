"use client";
import { PersonForm } from "@/components/people/person-form";
import { Load, PageHead } from "@/components/ui";
import { useData } from "@/lib/hooks";
import type { HrSummary } from "@/lib/types";

export default function NewPerson() {
  const summary = useData<HrSummary>("/hr/summary");
  return <><PageHead title="Add a person" lead="They won’t get an email until you invite them." back={["/people", "People"]} /><Load from={summary} label="the form">{(s) => <PersonForm summary={s} />}</Load></>;
}
