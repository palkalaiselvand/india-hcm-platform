import type { PayDetails, PersonDocument } from "./types";

/** The papers payroll can't do without. A number already in the person's pay details counts, so nobody is asked twice. */
export function papersToAdd(documents: PersonDocument[], pay: Pick<PayDetails, "panEnding">) {
  return pay.panEnding || documents.some((d) => d.docType === "PAN" && d.status !== "Rejected") ? [] : ["PAN"];
}
