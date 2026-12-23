"use client";
import { useState } from "react";
import { Icon } from "@/components/icon";
import { Button } from "@/components/ui";
import { useToast } from "@/components/overlays";
import { api } from "@/lib/api";
import type { Run } from "@/lib/types";

/** Everything made from an approved payroll, from the figures that were approved. */
export function RunFiles({ run, held, prepare }: { run: Run; held: number; prepare: boolean }) {
  const toast = useToast();
  const [busy, setBusy] = useState("");
  const save = async (name: string, path: string, file: string) => {
    setBusy(name);
    try { await api.download(path, file); toast.saved(`${name} downloaded`); } catch (e) { toast.failed((e as Error).message); } finally { setBusy(""); }
  };
  const files: [string, string, string][] = [
    ...(prepare ? [["Bank file", `/compliance/${run.id}/bank-file`, `bank-file-${run.month}.csv`] as [string, string, string]] : []),
    ...(prepare && held ? [["Bank file for held pay", `/compliance/${run.id}/bank-file?held=true`, `bank-file-held-${run.month}.csv`] as [string, string, string]] : []),
    ...(prepare ? [["PF return", `/compliance/${run.id}/pf-return`, `pf-return-${run.month}.txt`] as [string, string, string]] : []),
    ["Salary register", `/reports/payroll/${run.id}.csv`, `salary-register-${run.month}.csv`], ["Accounts journal", `/reports/journal/${run.id}.csv`, `payroll-journal-${run.month}.csv`],
  ];
  return <ul className="plain stack">{files.map(([name, path, file]) => <li key={name} className="line between g12" style={{ borderTop: "1px solid color-mix(in srgb, currentColor 18%, transparent)", minHeight: 56 }}><span className="line g10"><Icon name="document" />{name}</span><Button kind="quiet" size={44} busy={busy === name} label={`Download ${name.toLowerCase()}`} onClick={() => void save(name, path, file)}>Download</Button></li>)}</ul>;
}
