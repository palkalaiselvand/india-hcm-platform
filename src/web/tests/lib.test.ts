import { readFileSync } from "node:fs";
import { describe, expect, it } from "vitest";
import { addDays, ago, clockTime, dayRange, inDays, list, plural, rupees, shortRupees, signed, toNumber, typedRupees } from "@/lib/format";
import { readCsv, writeCsv } from "@/lib/csv";
import { isWeekend, monday } from "@/lib/calendar";
import { papersToAdd } from "@/lib/documents";
import { NAV, allowed, isCurrent, navFor, safeNext, sideNavFor } from "@/lib/nav";
import { PLANS } from "@/lib/plans";
import type { PersonDocument } from "@/lib/types";

describe("money", () => {
  it("groups rupees the Indian way", () => { expect(rupees(1343412)).toBe("₹13,43,412"); expect(rupees(-200)).toBe("−₹200"); expect(rupees(100.5)).toBe("₹100.50"); });
  it("uses lakh and crore for headlines", () => { expect(shortRupees(22100000)).toBe("₹2.21 crore"); expect(shortRupees(1480000)).toBe("₹14.8 lakh"); expect(shortRupees(96800)).toBe("₹96,800"); });
  it("shows which way pay moved", () => { expect(signed(500)).toBe("+₹500"); expect(signed(-500)).toBe("−₹500"); });
  it("reads what people type and refuses the rest", () => { expect(toNumber("₹2,25,000")).toBe(225000); expect(toNumber("")).toBeNull(); expect(toNumber("12abc")).toBeNull(); expect(toNumber("-5")).toBeNull(); expect(typedRupees("225000")).toBe("2,25,000"); });
});

describe("dates", () => {
  it("keeps a calendar date on its own day in every time zone", () => { expect(dayRange("2026-12-28", "2026-12-29")).toBe("28 to 29 December"); expect(dayRange("2026-12-31", "2027-01-02")).toBe("31 December to 2 January"); });
  it("counts from today", () => { expect(inDays("2026-12-25", "2026-12-24")).toBe("Tomorrow"); expect(inDays("2026-12-20", "2026-12-24")).toBe("4 days ago"); expect(addDays("2026-12-31", 1)).toBe("2027-01-01"); });
  it("says when something happened in Indian time", () => { const now = new Date("2026-12-24T10:00:00Z"); expect(ago("2026-12-24T09:59:40Z", now)).toBe("Just now"); expect(ago("2026-12-24T09:30:00Z", now)).toBe("30 minutes ago"); expect(ago("2026-12-22T20:00:00Z", now)).toMatch(/^Yesterday, 1:30/); });
  it("reads shift times", () => { expect(clockTime("09:00:00")).toBe("9 am"); expect(clockTime("18:30:00")).toBe("6:30 pm"); expect(clockTime("00:00")).toBe("12 am"); });
  it("follows the workspace's weekend", () => { expect(isWeekend("2026-12-26", "SaturdayAndSunday")).toBe(true); expect(isWeekend("2026-12-26", "SundayOnly")).toBe(false); expect(isWeekend("2026-12-27", "SundayOnly")).toBe(true); expect(monday("2026-12-27")).toBe("2026-12-21"); });
});

describe("words", () => {
  it("agrees with the number", () => { expect(plural(1, "person", "people")).toBe("1 person"); expect(plural(0, "day")).toBe("0 days"); expect(list(["Asha", "Dev", "Ravi"])).toBe("Asha, Dev and Ravi"); });
});

describe("CSV", () => {
  it("reads quotes, commas and line breaks inside a cell", () => expect(readCsv('\uFEFFname,note\r\n"Rao, Arjun","He said ""hi""\nthen left"\r\n\r\n')).toEqual([["name", "note"], ["Rao, Arjun", 'He said "hi"\nthen left']]));
  it("writes back what it read", () => { const rows = [["a,b", 'c"d'], ["e\nf", "g"]]; expect(readCsv(writeCsv(rows))).toEqual(rows); });
});

describe("the menu", () => {
  const can = (...mine: string[]) => (...anyOf: string[]) => anyOf.some((p) => mine.includes(p));
  const pages = (groups: typeof NAV) => groups.flatMap((g) => g.items.map((i) => i.href));
  it("shows an employee only their own pages", () => expect(pages(navFor(can()))).toEqual(["/home", "/goals", "/time", "/calendar", "/expenses", "/my-pay", "/assets", "/documents", "/settings"]));
  it("closes payroll to a manager", () => expect(allowed(NAV.flatMap((g) => g.items).find((i) => i.href === "/payroll")!, can("employee.read", "leave.approve"))).toBe(false));
  it("does not put My pay beside Payroll", () => expect(pages(sideNavFor(can("payroll.read")))).not.toContain("/my-pay"));
  it("marks the page someone is on, and not one that only starts the same", () => { expect(isCurrent("/people", "/people/import")).toBe(true); expect(isCurrent("/time", "/timesheet")).toBe(false); });
  it("only returns to pages of this app after sign-in", () => { expect(safeNext("?next=/payroll/1")).toBe("/payroll/1"); for (const bad of ["//evil.example", "/\\evil.example", "https://evil.example", "/login", ""]) expect(safeNext(`?next=${encodeURIComponent(bad)}`)).toBe("/home"); });
});

describe("papers", () => {
  const pan = { docType: "PAN", status: "PendingVerification" } as PersonDocument;
  it("never asks for a PAN that payroll already has", () => { expect(papersToAdd([], { panEnding: "234F" })).toEqual([]); expect(papersToAdd([pan], { panEnding: "" })).toEqual([]); });
  it("asks again when it was not accepted", () => expect(papersToAdd([{ ...pan, status: "Rejected" }], { panEnding: "" })).toEqual(["PAN"]));
});

it("shows the prices that the API bills", () => {
  const source = readFileSync("../modules/Hcm.Domain/Platform.cs", "utf8");
  const billed = [...source.matchAll(/new\("(\w+)", "(\w+)", (\d+), \[/g)].map(([, id, name, price]) => ({ id, name, price: Number(price) }));
  expect(PLANS.map(({ id, name, price }) => ({ id, name, price }))).toEqual(billed);
});
