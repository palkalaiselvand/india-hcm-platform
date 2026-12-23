export type Lang = "en" | "hi" | "ta";
export const STRINGS: Record<Lang, Record<string, string>> = {
  en: { home: "Home", employees: "Employees", payroll: "Payroll", marketplace: "Marketplace",
        myPayslips: "My Payslips", timeLeave: "Time & Leave", import: "Import" },
  hi: { home: "होम", employees: "कर्मचारी", payroll: "वेतन", marketplace: "मार्केटप्लेस",
        myPayslips: "मेरी पेस्लिप", timeLeave: "समय और छुट्टी", import: "आयात" },
  ta: { home: "முகப்பு", employees: "ஊழியர்கள்", payroll: "சம்பளம்", marketplace: "சந்தை",
        myPayslips: "என் சம்பளச் சீட்டு", timeLeave: "நேரம் & விடுப்பு", import: "இறக்குமதி" },
};
export function currentLang(): Lang {
  if (typeof window === "undefined") return "en";
  const saved = window.localStorage.getItem("hcm-lang");
  return saved === "hi" || saved === "ta" ? saved : "en";
}
