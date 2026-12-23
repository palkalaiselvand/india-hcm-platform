"use client";
import { useState } from "react";
import { Button } from "./ui";
import { TextField } from "./fields";
import { Modal } from "./overlays";
import { firstName } from "@/lib/format";

export type Invited = { url: string | null; emailed: boolean };

/** The link lets someone set a password, so it is shown once and only to the person who made it. */
export function InviteLink({ name, link, onClose, reset }: { name: string; link: Invited; onClose: () => void; reset?: boolean }) {
  const [copied, setCopied] = useState(false);
  const who = firstName(name);
  return (
    <Modal title={reset ? `A new password link for ${who}` : `${who} is invited`} onClose={onClose}>
      {link.url ? <><p>Send {who} this link yourself. It works once, for {reset ? "30 minutes" : "7 days"}, and anyone with it can set the password.</p><TextField label="Link" value={link.url} onChange={() => undefined} /></>
        : <p>We’ve emailed {who} a link. It works once, for {reset ? "30 minutes" : "7 days"}.</p>}
      <div className="row end g10"><Button kind={link.url ? "quiet" : "main"} onClick={onClose}>Done</Button>{link.url && <Button icon={copied ? "check" : undefined} onClick={() => { void navigator.clipboard.writeText(link.url!).then(() => setCopied(true)); }}>{copied ? "Copied" : "Copy link"}</Button>}</div>
    </Modal>
  );
}
