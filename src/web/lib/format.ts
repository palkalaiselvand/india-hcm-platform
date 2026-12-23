/** Rupees in Indian grouping, and dates the way people say them. */
const ZONE = "Asia/Kolkata";
const whole = new Intl.NumberFormat("en-IN", { maximumFractionDigits: 0 });
const exact = new Intl.NumberFormat("en-IN", { minimumFractionDigits: 2, maximumFractionDigits: 2 });

export function rupees(amount: number): string {
  const text = Number.isInteger(amount) ? whole.format(Math.abs(amount)) : exact.format(Math.abs(amount));
  return `${amount < 0 ? "−" : ""}₹${text}`;
}
/** Without the sign, for wide tables where every column is money. */
export const plain = (amount: number) => rupees(amount).replace("₹", "");
export const minus = (amount: number) => (amount === 0 ? "₹0" : rupees(-amount));
export const signed = (amount: number) => (amount > 0 ? `+${rupees(amount)}` : rupees(amount));

/** For headline figures: ₹2.21 crore, ₹14.8 lakh, ₹96,800. */
export function shortRupees(amount: number): string {
  if (amount >= 1e7) return `₹${trim(amount / 1e7, 2)} crore`;
  if (amount >= 1e5) return `₹${trim(amount / 1e5, 1)} lakh`;
  return rupees(Math.round(amount));
}
export const trim = (value: number, digits: number) => String(Number(value.toFixed(digits)));

/** A calendar date such as 2026-12-28 has no time zone, so it is read as UTC and shown as UTC. */
const isDay = (value: string) => /^\d{4}-\d{2}-\d{2}$/.test(value);
function show(value: string, options: Intl.DateTimeFormatOptions) {
  return new Intl.DateTimeFormat("en-IN", { timeZone: isDay(value) ? "UTC" : ZONE, ...options }).format(new Date(value));
}
export const day = (value: string) => show(value, { day: "numeric", month: "long" });
export const shortDay = (value: string) => show(value, { day: "numeric", month: "short" });
export const fullDay = (value: string) => show(value, { day: "numeric", month: "long", year: "numeric" });
export const weekday = (value: string) => show(value, { weekday: "long" });
export const time = (value: string) => show(value, { hour: "numeric", minute: "2-digit", hour12: true });
/** "2026-11" as November 2026 or November. */
export const month = (value: string, year = true) => show(`${value.slice(0, 7)}-01`, { month: "long", ...(year ? { year: "numeric" } : {}) });
export const clockTime = (value: string) => {
  const [h, m] = value.split(":").map(Number);
  return `${h % 12 || 12}${m ? `:${String(m).padStart(2, "0")}` : ""} ${h < 12 ? "am" : "pm"}`;
};

export const todayInIndia = (now = new Date()) => new Intl.DateTimeFormat("en-CA", { timeZone: ZONE }).format(now);
export const daysBetween = (from: string, to: string) => Math.round((Date.parse(to.slice(0, 10)) - Date.parse(from.slice(0, 10))) / 864e5);
export const addDays = (date: string, days: number) => new Date(Date.parse(date) + days * 864e5).toISOString().slice(0, 10);

export function dayRange(from: string, to: string) {
  if (from === to) return day(from);
  return from.slice(0, 7) === to.slice(0, 7) ? `${Number(from.slice(8))} to ${day(to)}` : `${day(from)} to ${day(to)}`;
}
export function inDays(date: string, today = todayInIndia()) {
  const n = daysBetween(today, date);
  return n === 0 ? "Today" : n === 1 ? "Tomorrow" : n > 0 ? `In ${n} days` : n === -1 ? "Yesterday" : `${-n} days ago`;
}
/** When something happened: minutes and hours for today, then the weekday, then the date. */
export function ago(value: string, now = new Date()) {
  const minutes = Math.floor((now.getTime() - Date.parse(value)) / 6e4);
  if (minutes < 1) return "Just now";
  if (minutes < 60) return minutes === 1 ? "1 minute ago" : `${minutes} minutes ago`;
  const days = daysBetween(todayInIndia(new Date(value)), todayInIndia(now));
  if (days === 0) return `Today, ${time(value)}`;
  if (days === 1) return `Yesterday, ${time(value)}`;
  if (days < 7) return weekday(value);
  return value.slice(0, 4) === String(now.getFullYear()) ? day(value) : fullDay(value);
}

export const plural = (count: number, one: string, many = `${one}s`) => `${whole.format(count)} ${count === 1 ? one : many}`;
const WORDS = ["No", "One", "Two", "Three", "Four", "Five", "Six", "Seven", "Eight", "Nine"];
export const inWords = (count: number) => WORDS[count] ?? String(count);
export const list = (names: string[]) => (names.length < 2 ? names.join("") : `${names.slice(0, -1).join(", ")} and ${names.at(-1)}`);
export const firstName = (name: string) => name.trim().split(/\s+/)[0];
/** Reads "2,25,000" or "₹225000" as a number. An empty or wrong value is null. */
export const toNumber = (text: string) => (/^\d+(\.\d{1,2})?$/.test(text.replace(/[₹,\s]/g, "")) ? Number(text.replace(/[₹,\s]/g, "")) : null);
export const typedRupees = (text: string) => {
  const [rs, paise] = text.replace(/[^\d.]/g, "").split(".");
  return `${rs ? whole.format(Number(rs)) : ""}${paise === undefined ? "" : `.${paise.slice(0, 2)}`}`;
};
