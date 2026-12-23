"use client";
import { useState } from "react";
import { IconButton } from "@/components/ui";
import { addDays, day, month as monthName, todayInIndia } from "@/lib/format";
import { isWeekend } from "@/lib/calendar";

/** Tap the first day, then the last. Holidays are filled in and today has a ring. */
export function MonthPicker({ from, to, onChange, holidays, weekend }: { from: string; to: string; onChange: (from: string, to: string) => void; holidays: Record<string, string>; weekend: string }) {
  const today = todayInIndia();
  const [shown, setShown] = useState((from || today).slice(0, 7));
  const first = `${shown}-01`;
  const blanks = (new Date(first).getUTCDay() + 6) % 7;
  const [y, m] = shown.split("-").map(Number);
  const days = new Date(Date.UTC(y, m, 0)).getUTCDate();
  const step = (n: number) => { const d = new Date(Date.UTC(y, m - 1 + n, 1)); setShown(d.toISOString().slice(0, 7)); };
  const pick = (date: string) => (from && from === to && date > from ? onChange(from, date) : onChange(date, date));
  return (
    <section className="stack g8" aria-label="Choose the days">
      <div className="line between"><strong className="item" aria-live="polite">{monthName(first)}</strong><span className="line"><IconButton icon="back" label="Previous month" onClick={() => step(-1)} /><IconButton icon="next" label="Next month" onClick={() => step(1)} right /></span></div>
      <div className="days">
        {["M", "T", "W", "T", "F", "S", "S"].map((d, i) => <span key={i} className="small muted" aria-hidden="true">{d}</span>)}
        {Array.from({ length: blanks }, (_, i) => <span key={`b${i}`} />)}
        {Array.from({ length: days }, (_, i) => {
          const date = addDays(first, i);
          const on = !!from && date >= from && date <= to;
          const className = [on && "on", on && date === from && "first", on && date === to && "last", holidays[date] && !on && "holiday", date === today && "today", (isWeekend(date, weekend) || date < today) && !on && "off"].filter(Boolean).join(" ");
          return <button key={date} type="button" className={className} aria-pressed={on} aria-label={`${day(date)}${holidays[date] ? `, ${holidays[date]}, holiday` : ""}`} onClick={() => pick(date)}>{i + 1}</button>;
        })}
      </div>
    </section>
  );
}
