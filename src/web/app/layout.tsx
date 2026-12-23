import "./globals.css";
import type { ReactNode } from "react";

export const metadata = {
  title: "India HCM",
  description: "HR, Time, Onboarding, Payroll and Tax for India",
  manifest: "/manifest.json",
};
export const viewport = { themeColor: "#0f766e", width: "device-width", initialScale: 1 };
const NAV = [["Home", "/"], ["Employees", "/employees"], ["Time & Leave", "/time"], ["Payroll", "/payroll"],
  ["Performance", "/performance"], ["Recruitment", "/recruitment"], ["Assets", "/assets"],
  ["Expenses", "/expenses"], ["Holidays & Shifts", "/calendar"], ["Billing", "/billing"],
  ["Marketplace", "/marketplace"], ["My Payslips", "/me"], ["More", "/more"]];
const BOTTOM_NAV = [["Home", "/"], ["Employees", "/employees"], ["Time", "/time"], ["Payroll", "/payroll"], ["More", "/more"]];

export default function RootLayout({ children }: { children: ReactNode }) {
  return (
    <html lang="en-IN"><body>
      <script dangerouslySetInnerHTML={{ __html:
        "if('serviceWorker' in navigator){navigator.serviceWorker.register('/sw.js')}" }} />
      <div className="shell">
        <aside className="sidebar">
          <strong>India HCM</strong>
          {NAV.map(([label, href]) => <a key={label} href={href}>{label}</a>)}
        </aside>
        <main className="main">{children}</main>
        <nav className="bottom-nav" aria-label="Primary">
          {BOTTOM_NAV.map(([label, href]) => <a key={label} href={href}>{label}</a>)}
        </nav>
      </div>
    </body></html>
  );
}
