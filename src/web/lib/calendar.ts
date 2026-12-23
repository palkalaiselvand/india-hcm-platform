import type { Holiday } from "./types";

/** The same rule the API uses. */
export const isWeekend = (date: string, weekend: string) => { const d = new Date(date).getUTCDay(); return d === 0 || (d === 6 && weekend !== "SundayOnly"); };
export const byDate = (holidays: Holiday[] = []) => Object.fromEntries(holidays.map((h) => [h.date, h.name]));
/** Monday of the week a date falls in. */
export const monday = (date: string) => { const d = new Date(date); d.setUTCDate(d.getUTCDate() - ((d.getUTCDay() + 6) % 7)); return d.toISOString().slice(0, 10); };
