"use client";
import { useRouter } from "next/navigation";
import { PageHead } from "@/components/ui";
import { useToast } from "@/components/overlays";
import { ClaimPage } from "@/components/expense-form";

export default function NewClaim() {
  const router = useRouter();
  const toast = useToast();
  return <><PageHead title="New claim" back={["/expenses", "Expenses"]} /><ClaimPage onSent={() => { toast.done("Claim sent"); router.push("/expenses"); }} /></>;
}
