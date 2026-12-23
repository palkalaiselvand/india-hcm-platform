"use client";
import Link from "next/link";
import { usePathname } from "next/navigation";
import type { ReactNode } from "react";
import { PageHead } from "./ui";
import { useSession } from "@/lib/session";

const TABS: [string, string, string?][] = [["/settings", "Users and roles", "tenant.admin"], ["/settings/security", "Security"], ["/settings/audit", "Audit log", "audit.read"], ["/settings/company", "Company", "tenant.admin"]];

/** The four settings pages share one title. Someone who can open only one of them does not see tabs. */
export function SettingsHead({ children }: { children?: ReactNode }) {
  const { can } = useSession();
  const path = usePathname();
  const tabs = TABS.filter(([, , needs]) => !needs || can(needs));
  return <><PageHead title="Settings">{children}</PageHead>{tabs.length > 1 && <nav aria-label="Settings sections" className="switcher">{tabs.map(([href, label]) => <Link key={href} href={href} aria-current={path === href ? "page" : undefined}>{label}</Link>)}</nav>}</>;
}
