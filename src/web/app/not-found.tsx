import type { Metadata } from "next";
import { Button, State } from "@/components/ui";

export const metadata: Metadata = { title: "Page not found" };

export default function NotFound() {
  return <main className="alone"><State page icon="search" tone="info" title="We couldn’t find that page" action={<Button href="/home" size={44}>Go home</Button>}>It may have moved, or the link may be wrong.</State></main>;
}
