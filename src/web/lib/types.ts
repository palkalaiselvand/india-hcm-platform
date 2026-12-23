/** Shapes the API returns. Only the fields the pages use. */
export type Employee = {
  id: string; employeeCode: string; fullName: string; email: string; department: string; designation: string; location: string; phone: string; grade: string; employmentType: string;
  status: string; joiningDate: string; exitDate: string | null; managerEmployeeCode: string | null; managerName: string | null;
};
export type ListedEmployee = Employee & { onLeave: boolean; payroll: string | null };
export type EmployeeDetail = Employee & { managerId: string | null; signIn: string | null };
export type HrSummary = { total: number; active: number; byStatus: Record<string, number>; byDepartment: Record<string, number>; byLocation: Record<string, number>; nextCode: string };
export type Named = { id: string; name: string };
export type Place = Named & { city: string; state: string };

export type Salary = {
  id: string; employeeCode: string; monthlyBasic: number; monthlyHra: number; monthlyAllowances: number; monthlyGross: number; state: string; regime: string; annualDeductions: number;
  effectiveFrom: string; reason: string; approvedByName: string; createdAt: string;
};
export type Waiting = { id: string; detail: string; requestedByName: string } | null;
export type PayDetails = { bankName: string; ifsc: string; accountEnding: string; panEnding: string; uanEnding: string; esiEnding: string; hasBankAccount: boolean; waiting: Waiting };
export type PersonPay = { current: Salary | null; history: Salary[]; waiting: Waiting; payDetails: PayDetails; rules: { states: string[] } | null };
export type ChangeResult = { applied: boolean; request: { id: string; title: string } | null };

export type Leave = { id: string; employeeCode: string; leaveType: string; from: string; to: string; days: number; reason: string; status: string; requestedAt: string; decidedByName: string; decidedAt: string | null; decisionNote: string };
export type Balance = { leaveType: string; quota: number; used: number; waiting: number; balance: number };
export type Holiday = { id: string; date: string; name: string; kind: string };
export type Goal = { id: string; employeeCode: string; employeeName?: string; department?: string; title: string; description: string; weightage: number; progress: number; status: string; dueDate: string; canChange?: boolean };
export type PersonDocument = { id: string; employeeCode: string; employeeName: string; docType: string; maskedNumber: string; fileName: string; status: string; expiresOn: string | null; canReveal: boolean };
export type Asset = { id: string; assetTag: string; name: string; category: string; assignedTo: string | null; assignedName?: string | null; status: string; holderLeft?: boolean; holderLeftOn?: string | null; holderEmail?: string | null };

export type Run = {
  id: string; month: string; label: string; status: string; employeeCount: number; totalGross: number; totalNet: number; taxRuleVersion: number; createdAt: string; preparedByName: string; submittedAt: string | null;
  approvedByName: string; approvedAt: string | null; paidAt: string | null; sharedAt: string | null; sentBackNote: string; duplicate: boolean;
};
export type Headline = { month: string; label: string; payday: string; runId: string | null; status: string; people: number; net: number; openItems: number; step: number; approver: string | null; approvedBy: string };
export type Payslip = {
  id: string; employeeCode: string; employeeName: string; month: string; label: string; designation: string; department: string; status: string; paidAt: string | null; taxRuleVersion: number;
  daysInMonth: number; paidDays: number; unpaidDays: number; fullMonthGross: number; gross: number; basic: number; hra: number; allowances: number; reimbursements: number;
  pf: number; esi: number; professionalTax: number; tds: number; net: number; state: string; regime: string; bankName: string; accountEnding: string; panEnding: string; uanEnding: string;
  onHold: boolean; holdReason: string; employerPf: number; employerEsi: number; joinedOn: string | null; leftOn: string | null;
};
export type PayIssue = { key: string; kind: string; employeeCodes: string[]; title: string; detail: string; options: { action: string; label: string; outcome: string }[]; decision: string | null };
export type RunDetail = {
  run: Run; payday: string; attendanceLocks: string; step: number; issues: PayIssue[]; openItems: number; approver: string | null; canApprove: boolean; preparedByMe: boolean;
  previous: { month: string; label: string; net: number } | null; movements: { label: string; amount: number; people: number }[];
  changes: { slip: Payslip; previousNet: number | null; change: number; reason: string }[]; held: number; heldNet: number; costs: { kind: string; detail: string; amount: number; due: string }[];
};
export type Claim = { id: string; employeeCode: string; employeeName?: string; category: string; amount: number; expenseDate: string; description: string; status: string; decidedByName: string; decisionNote: string; paidMonth?: string | null; department?: string };

export const EMPLOYMENT: [string, string][] = [["FullTime", "Full time"], ["PartTime", "Part time"], ["Contract", "Contract"], ["Intern", "Intern"]];
export type Slab = { from: number; to: number | null; ratePercent: number };
export type PtSlab = { fromGross: number; monthly: number; february: number | null };
export type TaxRules = {
  version: number; financialYear: string; effectiveFrom: string; summary: string; newRegimeSlabs: Slab[]; oldRegimeSlabs: Slab[]; newStandardDeduction: number; oldStandardDeduction: number;
  newRebateLimit: number; newRebateMax: number; oldRebateLimit: number; oldRebateMax: number; newRebateMarginalRelief: boolean; cessPercent: number; pfRatePercent: number; pfEmployerRatePercent: number; pfWageCeiling: number;
  esiEmployeeRatePercent: number; esiEmployerRatePercent: number; esiWageThreshold: number; esiRoundUp: boolean; professionalTaxSlabs: Record<string, PtSlab[]> | null; professionalTaxMonthlyByState: Record<string, number>;
  salaryTdsCertificate: string; salaryTdsReturn: string; states: string[];
};
export type RuleVersion = { version: number; financialYear: string; effectiveFrom: string; summary: string; publishedByName: string; approvedByName: string; publishedAt: string | null };
export type RulesPage = {
  current: TaxRules; versions: RuleVersion[]; approver: string | null;
  proposal: { id: string; title: string; detail: string; requestedByName: string; requestedAt: string; rules: TaxRules; canDecide: boolean; mine: boolean } | null;
};
export type RulePreview = { affected: number; totalChange: number; sample: { employeeCode: string; name: string; before: number; after: number }[] };
export type Settings = {
  companyName: string; legalName: string; pan: string; tan: string; gstin: string; pfCode: string; esiCode: string; payday: number; attendanceLockDay: number; weekend: string; brandColour: string;
  secondApproverForPayroll: boolean; secondApproverForBankChanges: boolean; flagSharedBankAccounts: boolean; mfaForAdmins: boolean; mfaForEveryone: boolean; emailNewDevices: boolean; unrecordedDaysAreUnpaid: boolean;
  debitAccountEnding: string; debitIfsc: string; usersWithMfa: number; users: number; ssoEnabled: boolean; emailEnabled: boolean;
};
