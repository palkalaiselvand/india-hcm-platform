"use client";
import { PageHead } from "@/components/ui";
import { useAlerts } from "@/components/shell";

export default function Notifications() {
  const { list, markRead } = useAlerts();
  return <><PageHead title="Notifications" back={["/home", "Home"]} />{list}{markRead}</>;
}
