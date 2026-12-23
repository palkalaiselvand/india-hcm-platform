"use client";
import { Button, State } from "@/components/ui";

/** Shown when a page breaks, instead of a blank screen. Nothing already saved is lost. */
export default function PageError({ reset }: { error: Error; reset: () => void }) {
  return <main className="alone"><State page icon="warning" tone="problem" title="Something went wrong on this page" action={<Button size={44} onClick={reset}>Try again</Button>}>What you saved is safe. If it keeps happening, tell your workspace owner what you were doing.</State></main>;
}
