import Link from "next/link";
import type { ReactNode } from "react";
import { Logo } from "./icon";

const HELP = process.env.NEXT_PUBLIC_SUPPORT_EMAIL;

/** The split screen around every page people see before they are signed in. */
export function Gate({ title, lead, children }: { title: string; lead: string; children: ReactNode }) {
  return (
    <div className="gate">
      <header className="welcome on-night">
        <Link href="/" className="line g12" style={{ color: "inherit", textDecoration: "none" }}><Logo large /><strong className="h3 wide">India HCM</strong></Link>
        <div className="stack g16"><h2>{title}</h2><p>{lead}</p></div>
        <span className="help" style={{ color: "var(--night-muted)" }}>{HELP ? <>Need a hand? Write to <a style={{ color: "inherit" }} href={`mailto:${HELP}`}>{HELP}</a></> : "Need a hand? Ask the person who runs your workspace."}</span>
      </header>
      <main><div><div>{children}</div></div></main>
    </div>
  );
}
