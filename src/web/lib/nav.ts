import type { IconName } from "@/components/icon";

/**
 * Every page in the app, in one place. The side menu, the phone's More page and search all read it.
 * `needs` lists permissions, any one of which opens the page; without it the page is for everyone,
 * and shows people without a wider role only their own records.
 */
export type NavItem = { label: string; href: string; icon: IconName; needs?: string[]; also?: string };
export type NavGroup = { label?: string; items: NavItem[] };

export const NAV: NavGroup[] = [
  { items: [
    { label: "Home", href: "/home", icon: "home" },
    { label: "Approvals", href: "/approvals", icon: "approvals", needs: ["leave.approve", "payroll.approve", "paydetails.manage", "tax.manage"] },
  ] },
  { label: "People", items: [
    { label: "People", href: "/people", icon: "people", needs: ["employee.read"], also: "employees directory who’s who" },
    { label: "Onboarding", href: "/onboarding", icon: "joiner", needs: ["employee.write"], also: "new joiners" },
    { label: "Hiring", href: "/hiring", icon: "briefcase", needs: ["employee.write"], also: "jobs candidates recruitment" },
    { label: "Goals and reviews", href: "/goals", icon: "target", also: "performance" },
  ] },
  { label: "Time", items: [
    { label: "Time and leave", href: "/time", icon: "clock", also: "attendance clock in apply for leave" },
    { label: "Holidays and shifts", href: "/calendar", icon: "calendar" },
  ] },
  { label: "Pay", items: [
    { label: "Payroll", href: "/payroll", icon: "rupee", needs: ["payroll.read"], also: "salaries payslips run" },
    { label: "Tax rules", href: "/tax-rules", icon: "scales", needs: ["payroll.read"], also: "pf esi tds professional tax" },
    { label: "Compliance", href: "/compliance", icon: "shield", needs: ["payroll.read", "audit.read"], also: "filings registers form 130 reports" },
    { label: "Expenses", href: "/expenses", icon: "receipt", also: "claims" },
    { label: "My pay", href: "/my-pay", icon: "card", also: "payslip bank details" },
  ] },
  { label: "Workspace", items: [
    { label: "Assets", href: "/assets", icon: "laptop", also: "laptops equipment my stuff" },
    { label: "Documents", href: "/documents", icon: "document", also: "pan aadhaar papers" },
    { label: "Integrations", href: "/integrations", icon: "plug", needs: ["tenant.admin"], also: "api keys webhooks" },
    { label: "Billing", href: "/billing", icon: "card", needs: ["tenant.admin"], also: "plan invoices" },
    { label: "Settings", href: "/settings", icon: "settings", also: "users roles security two-step audit log company password" },
  ] },
];

export const PHONE_NAV: NavItem[] = [
  { label: "Home", href: "/home", icon: "home" },
  { label: "Leave", href: "/time", icon: "calendar" },
  { label: "Pay", href: "/my-pay", icon: "rupee" },
  { label: "Claims", href: "/expenses", icon: "receipt" },
  { label: "More", href: "/more", icon: "more" },
];

export const allowed = (item: NavItem, can: (...anyOf: string[]) => boolean) => !item.needs || can(...item.needs);
export const isCurrent = (href: string, path: string) => path === href || path.startsWith(`${href}/`);
export const navFor = (can: (...anyOf: string[]) => boolean) =>
  NAV.map((group) => ({ ...group, items: group.items.filter((item) => allowed(item, can)) })).filter((group) => group.items.length);

/** People who run payroll reach their own pay from their picture in the top bar, so it does not sit beside Payroll. */
export const sideNavFor = (can: (...anyOf: string[]) => boolean) =>
  navFor(can).map((group) => ({ ...group, items: group.items.filter((item) => item.href !== "/my-pay" || !can("payroll.read")) }));

/** Only a page of this app, never an address someone put in the link. */
export function safeNext(search: string) {
  const next = new URLSearchParams(search).get("next") ?? "";
  return /^\/(?![/\\])/.test(next) && !/^\/(login|signup)\b/.test(next) ? next : "/home";
}
