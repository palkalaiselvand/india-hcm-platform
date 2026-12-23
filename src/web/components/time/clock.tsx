"use client";
import { useEffect, useState } from "react";
import { Button } from "@/components/ui";
import { Icon } from "@/components/icon";
import { useToast } from "@/components/overlays";
import { api } from "@/lib/api";
import { useAction, type Loaded } from "@/lib/hooks";
import { time, todayInIndia } from "@/lib/format";

export type Punch = { id: string; date: string; checkIn: string | null; checkOut: string | null };
export const worked = (p: Punch, now = Date.now()) => {
  if (!p.checkIn) return "";
  const minutes = Math.max(0, Math.floor(((p.checkOut ? Date.parse(p.checkOut) : now) - Date.parse(p.checkIn)) / 6e4));
  return `${Math.floor(minutes / 60)}h ${String(minutes % 60).padStart(2, "0")}m`;
};

/** The one thing most people open the app for each morning. */
export function ClockPanel({ punches, phone }: { punches: Loaded<Punch[]>; phone?: boolean }) {
  const toast = useToast();
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => { const timer = setInterval(() => setNow(Date.now()), 30_000); return () => clearInterval(timer); }, []);
  const today = punches.data?.find((p) => p.date === todayInIndia());
  const running = !!today?.checkIn && !today.checkOut;
  const punch = useAction(async () => {
    try { await api.post(`/me/attendance/clock-${running ? "out" : "in"}`); await punches.reload(); setNow(Date.now()); toast.saved(running ? "Clocked out" : "Clocked in"); }
    catch (e) { toast.failed((e as Error).message); await punches.reload(); }
  });
  const line = running ? `Clocked in at ${time(today.checkIn!)}` : today?.checkOut ? `Clocked out at ${time(today.checkOut)}` : "You haven’t clocked in today";
  const amount = today?.checkIn ? `${worked(today, now)}${running ? "" : " today"}` : "0h 00m";
  const label = running ? "Clock out" : today?.checkIn ? "Clock in again" : "Clock in";
  return phone ? (
    <section className="panel brand on-night" style={{ padding: 20 }}><div className="line between"><span>{line}</span><Icon name="clock" size={24} /></div><strong className="big" style={{ fontSize: 44 }}>{amount}</strong>
      <Button kind="marigold" size={56} full busy={punch.busy} onClick={() => void punch.run()}>{label}</Button></section>
  ) : (
    <section className="panel night on-night line between" style={{ flexDirection: "row", flexWrap: "wrap", gap: 24, alignItems: "center" }}><div className="stack g4"><span style={{ color: "var(--night-text)" }}>{line}</span><strong className="big" style={{ fontSize: 44 }}>{amount}</strong></div>
      <Button kind="marigold" size={56} icon="clock" busy={punch.busy} onClick={() => void punch.run()}>{label}</Button></section>
  );
}
