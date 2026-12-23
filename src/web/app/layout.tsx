import "./globals.css";
import type { ReactNode } from "react";

export const metadata = { title: "India HCM", description: "HR, Time, Onboarding, Payroll and Tax for India" };
const NAV = [["Home", "/"], ["Employees", "/employees"], ["Import", "/employees/import"], ["Time & Leave", "/time"], ["Payroll", "/payroll"], ["Marketplace", "/marketplace"], ["My Payslips", "/me"], ["More", "/login"]];

export default function RootLayout({ children }: { children: ReactNode }) {
  return (
    <html lang="en-IN"><body>
      <div className="shell">
        <aside className="sidebar">
          <strong>India HCM</strong>
          {NAV.map(([label, href]) => <a key={label} href={href}>{label}</a>)}
        </aside>
        <main className="main">{children}</main>
        <nav className="bottom-nav" aria-label="Primary">
          {NAV.map(([label, href]) => <a key={label} href={href}>{label}</a>)}
        </nav>
      </div>
    </body></html>
  );
}
