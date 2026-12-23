import { fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { useState, type ReactNode } from "react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import SignIn from "@/app/(gate)/login/page";
import PayrollRun from "@/app/(app)/payroll/[id]/page";
import Security from "@/app/(app)/settings/security/page";
import { AppShell } from "@/components/shell";
import { PersonField, TextField, type PersonOption } from "@/components/fields";
import { Confirm } from "@/components/overlays";
import { fakeApi, signedIn, type Call } from "./server";

const nav = vi.hoisted(() => ({ path: "/home", router: { replace: vi.fn(), push: vi.fn(), refresh: vi.fn(), back: vi.fn() } }));
vi.mock("next/navigation", () => ({ useRouter: () => nav.router, usePathname: () => nav.path, useParams: () => ({ id: "run-1" }), useSearchParams: () => new URLSearchParams() }));
vi.mock("next/link", () => ({ default: ({ children, ...rest }: { children: ReactNode; href: string }) => <a {...rest}>{children}</a> }));
beforeEach(() => { nav.path = "/home"; nav.router.replace.mockClear(); nav.router.push.mockClear(); });

const shell = (me: ReturnType<typeof signedIn>, extra: (c: Call) => { status?: number; body?: unknown } | undefined = () => undefined) => {
  localStorage.setItem("hcm_token", "t");
  return fakeApi((c) => extra(c) ?? (c.path === "/me" ? { body: me } : c.path === "/approvals/count" ? { body: { count: 0 } } : undefined));
};
const signIn = async () => { const user = userEvent.setup(); render(<SignIn />); await user.type(screen.getByLabelText("Workspace"), "TechNova-Solutions"); await user.type(screen.getByLabelText("Email"), "priya@technova.example"); await user.type(screen.getByLabelText("Password"), "Demo@12345"); await user.click(screen.getByRole("button", { name: "Sign in" })); return user; };
const result = { token: "t", refreshToken: "r", tenant: { slug: "technova-solutions" }, user: {}, mfaSetupRequired: false };

describe("signing in", () => {
  it("goes to Home and remembers the workspace", async () => {
    const calls = fakeApi((c) => (c.path === "/auth/login" ? { body: result } : { body: { ssoEnabled: false } }));
    await signIn();
    await waitFor(() => expect(nav.router.replace).toHaveBeenCalledWith("/home"));
    expect(calls.find((c) => c.path === "/auth/login")!.body).toMatchObject({ tenantSlug: "technova-solutions" });
    expect(localStorage.getItem("hcm_workspace")).toBe("technova-solutions");
  });
  it("asks for the code, and lets a wrong one be typed again", async () => {
    fakeApi((c) => { const code = (c.body as { mfaCode?: string } | undefined)?.mfaCode; return c.path !== "/auth/login" ? { body: { ssoEnabled: false } } : code === "123456" ? { body: result } : { status: 401, body: { error: code ? "That code didn’t work." : "Enter your code.", mfaRequired: true } }; });
    const user = await signIn();
    const boxes = () => within(screen.getByRole("group", { name: "6-digit code" })).getAllByRole("textbox") as HTMLInputElement[];
    await screen.findByRole("heading", { name: "Enter your 6-digit code" });
    await user.click(boxes()[0]); await user.keyboard("999999"); await user.click(screen.getByRole("button", { name: "Continue" }));
    expect((await screen.findByRole("alert")).textContent).toContain("That code didn’t work."); expect(boxes()[0].value).toBe("");
    fireEvent.paste(boxes()[0], { clipboardData: { getData: () => "123 456" } }); await user.click(screen.getByRole("button", { name: "Continue" }));
    await waitFor(() => expect(nav.router.replace).toHaveBeenCalledWith("/home"));
  });
  it("sends someone who must set up two-step sign-in to the page that does it", async () => {
    fakeApi((c) => (c.path === "/auth/login" ? { body: { ...result, mfaSetupRequired: true } } : { body: { ssoEnabled: false } }));
    await signIn();
    await waitFor(() => expect(nav.router.replace).toHaveBeenCalledWith("/settings/security"));
  });
});

describe("the frame around every page", () => {
  it("marks the page someone is on, names them, and lets them sign out", async () => {
    nav.path = "/payroll"; const calls = shell(signedIn());
    render(<AppShell><p>Runs</p></AppShell>);
    expect(await screen.findByText("Runs")).toBeTruthy();
    expect(within(screen.getAllByRole("navigation")[0]).getByRole("link", { name: "Payroll" }).getAttribute("aria-current")).toBe("page");
    await userEvent.click(screen.getByRole("button", { name: /Priya Menon/ })); await userEvent.click(await screen.findByRole("button", { name: "Sign out" }));
    await waitFor(() => expect(nav.router.replace).toHaveBeenCalledWith("/login"));
    expect(calls.some((c) => c.path === "/me")).toBe(true); expect(localStorage.getItem("hcm_token")).toBeNull();
  });
  it("says a page is private instead of loading it", async () => {
    nav.path = "/payroll"; shell(signedIn({ permissions: [], roles: ["Employee"] }));
    render(<AppShell><p>Runs</p></AppShell>);
    expect(await screen.findByText("This page is private")).toBeTruthy(); expect(screen.queryByText("Runs")).toBeNull();
  });
  it("comes back to the same page after sign-in", async () => {
    window.history.replaceState(null, "", "/payroll?month=2026-12"); fakeApi(() => undefined);
    render(<AppShell><p>Runs</p></AppShell>);
    await waitFor(() => expect(nav.router.replace).toHaveBeenCalledWith(`/login?next=${encodeURIComponent("/payroll?month=2026-12")}`)); window.history.replaceState(null, "", "/");
  });
});

describe("choosing a person", () => {
  const people = [{ employeeCode: "TN-000", fullName: "Rohan Kapoor", designation: "Director", status: "Active" }, { employeeCode: "TN-065", fullName: "Lakshmi Pillai", designation: "Accountant", status: "Active" }];
  function Form() { const [value, set] = useState<PersonOption | null>(null); return <><PersonField label="Person" value={value} onChange={set} /><output>{value?.employeeCode}</output></>; }
  it("never picks someone from the list before it catches up with what was typed", async () => {
    fakeApi((c) => (c.path.includes("search=") ? { body: { items: [people[1]] } } : { body: { items: people } }));
    const { container } = render(<Form />); const box = screen.getByRole("combobox", { name: "Person" });
    fireEvent.focus(box); await screen.findByRole("option", { name: /Rohan Kapoor/ });
    fireEvent.change(box, { target: { value: "Lak" } }); fireEvent.keyDown(box, { key: "Enter" });
    expect(container.querySelector("output")!.textContent).toBe("TN-065");
  });
});

it("a field joins its label, hint and error for screen readers", () => {
  const { rerender } = render(<TextField label="IFSC" value="" onChange={() => undefined} hint="11 letters and numbers" />);
  const box = screen.getByLabelText("IFSC"); const says = () => document.getElementById(box.getAttribute("aria-describedby")!)!.textContent;
  expect(says()).toBe("11 letters and numbers"); expect(box.getAttribute("aria-invalid")).toBeNull();
  rerender(<TextField label="IFSC" value="X" onChange={() => undefined} hint="11 letters and numbers" error="An IFSC looks like HDFC0001234." />);
  expect(says()).toBe("An IFSC looks like HDFC0001234."); expect(box.getAttribute("aria-invalid")).toBe("true");
});

it("a risky question keeps the window open and explains when it fails", async () => {
  const close = vi.fn();
  render(<Confirm risky title="Revoke Data warehouse?" yes="Revoke key" busy="Revoking" onClose={close} onYes={async () => { throw new Error("nope"); }}>It stops working.</Confirm>);
  await userEvent.click(screen.getByRole("button", { name: "Revoke key", hidden: true }));
  expect(await screen.findByRole("alert", { hidden: true })).toBeTruthy(); expect(close).not.toHaveBeenCalled();
});

describe("a payroll run", () => {
  const run = { id: "run-1", month: "2026-12", label: "December 2026", status: "Preview", employeeCount: 2, totalGross: 200000, totalNet: 180000, taxRuleVersion: 4, createdAt: "2026-12-20T05:00:00Z", preparedByName: "Priya Menon", submittedAt: null, approvedByName: "", approvedAt: null, paidAt: null, sharedAt: null, sentBackNote: "", duplicate: false };
  const issue = { key: "bank:TN-247", kind: "NoBankAccount", employeeCodes: ["TN-247"], title: "Divya Menon has no bank account", detail: "Her pay can’t be sent.", options: [{ action: "hold", label: "Hold her pay", outcome: "Pay on hold" }], decision: null as string | null };
  const detail = (over = {}, runOver = {}) => ({ run: { ...run, ...runOver }, payday: "2026-12-31", attendanceLocks: "2026-12-22", step: 2, issues: [issue], openItems: 1, approver: "Rohan Kapoor", canApprove: false, preparedByMe: true, previous: null, movements: [], changes: [], held: 0, heldNet: 0, costs: [], ...over });
  const open = (me: ReturnType<typeof signedIn>, answer: (c: Call) => { status?: number; body?: unknown } | undefined) => { nav.path = "/payroll/run-1"; const calls = shell(me, answer); render(<AppShell><PayrollRun /></AppShell>); return calls; };

  it("can't be sent until everything is fixed, then asks once more with the amount", async () => {
    let fixed = false;
    const calls = open(signedIn(), (c) => { if (c.path.endsWith("/decisions")) { fixed = true; return { body: {} }; } return c.path === "/payroll/runs/run-1" ? { body: detail(fixed ? { openItems: 0, issues: [{ ...issue, decision: "hold" }] } : {}) } : c.path.endsWith("/submit") ? { body: {} } : undefined; });
    const send = await screen.findByRole("button", { name: "Send for approval" }) as HTMLButtonElement;
    expect(send.disabled).toBe(true); expect(screen.getByText("Fix 1 item first")).toBeTruthy(); expect(screen.queryByRole("button", { name: "Approve payroll" })).toBeNull();
    await userEvent.click(screen.getByRole("button", { name: "Hold her pay" }));
    await waitFor(() => expect(send.disabled).toBe(false)); await userEvent.click(send);
    const box = document.querySelector("dialog")!; expect(box.textContent).toContain("₹1,80,000 for 2 people");
    await userEvent.click(within(box).getByRole("button", { name: "Send for approval", hidden: true }));
    await waitFor(() => expect(calls.some((c) => c.method === "POST" && c.path === "/payroll/runs/run-1/submit")).toBe(true));
  });
  it("offers approval only to the person who may approve it", async () => {
    open(signedIn({ permissions: ["employee.read", "payroll.read", "payroll.approve"] }), (c) => (c.path === "/payroll/runs/run-1" ? { body: detail({ openItems: 0, issues: [], canApprove: true, preparedByMe: false, step: 3 }, { status: "PendingApproval" }) } : undefined));
    await userEvent.click(await screen.findByRole("button", { name: "Approve payroll" }));
    expect(within(document.querySelector("dialog")!).getByRole("button", { name: "Approve ₹1,80,000", hidden: true })).toBeTruthy();
  });
  it("offers whoever prepared it only to take it back", async () => {
    open(signedIn(), (c) => (c.path === "/payroll/runs/run-1" ? { body: detail({ openItems: 0, issues: [], step: 3 }, { status: "PendingApproval" }) } : undefined));
    expect(await screen.findByRole("button", { name: "Take it back" })).toBeTruthy(); expect(screen.queryByRole("button", { name: "Approve payroll" })).toBeNull();
  });
});

it("two-step sign-in asks for one key, and can't be finished before the backup codes are saved", async () => {
  nav.path = "/settings/security";
  const calls = shell(signedIn({ permissions: [], roles: ["Employee"] }), (c) => c.path === "/me/mfa/enroll" ? { body: { secret: "ABCDEFGHIJKLMNOP", otpauth: "otpauth://totp/x?secret=ABCDEFGHIJKLMNOP" } } : c.path === "/me/mfa/verify" ? { body: { backupCodes: ["aaaa-1111", "bbbb-2222"] } } : c.path === "/me/sessions/list" ? { body: [] } : undefined);
  render(<AppShell><Security /></AppShell>);
  await userEvent.click(await screen.findByRole("button", { name: "Set it up" }));
  await userEvent.type(await screen.findByLabelText("Code from the app"), "123456"); await userEvent.click(screen.getByRole("button", { name: "Turn it on", hidden: true }));
  expect(await screen.findByText("bbbb-2222")).toBeTruthy(); expect(calls.filter((c) => c.path === "/me/mfa/enroll")).toHaveLength(1);
  const finish = screen.getByRole("button", { name: "Finish", hidden: true }) as HTMLButtonElement; expect(finish.disabled).toBe(true);
  await userEvent.click(screen.getByLabelText(/saved them/)); expect(finish.disabled).toBe(false);
});
