import { Suspense, type ReactNode } from "react";
import { AppShell } from "@/components/shell";

export default function Layout({ children }: { children: ReactNode }) {
  return <Suspense fallback={<div className="frame" />}><AppShell>{children}</AppShell></Suspense>;
}
