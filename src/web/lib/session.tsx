"use client";
import { usePathname, useRouter } from "next/navigation";
import { createContext, useCallback, useContext, useEffect, useState, type ReactNode } from "react";
import { ApiError, api, session } from "./api";

export type Me = {
  userId: string; tenant: string; tenantSlug: string; plan: string; fullName: string; email: string; roles: string[]; roleLabel: string;
  permissions: string[]; employeeCode: string | null; mfaEnabled: boolean; mfaSetupRequired: boolean; brandColour: string; weekend: string; unread: number;
};
type Session = { me: Me; can: (...anyOf: string[]) => boolean; refresh: () => Promise<void>; signOut: () => Promise<void> };

const SessionContext = createContext<Session | null>(null);
export const useSession = () => useContext(SessionContext)!;

/** Only someone signed in gets past here. Everyone else goes to sign in, and comes back to the same page after. */
export function SignedIn({ children, waiting, failed }: { children: ReactNode; waiting: ReactNode; failed: (error: ApiError, retry: () => void) => ReactNode }) {
  const router = useRouter();
  const path = usePathname();
  const [me, setMe] = useState<Me>();
  const [error, setError] = useState<ApiError>();

  const refresh = useCallback(async () => {
    try {
      const value = await api.get<Me>("/me");
      document.documentElement.dataset.brand = value.brandColour;
      setError(undefined);
      setMe(value);
    } catch (e) { setError(e as ApiError); }
  }, []);

  useEffect(() => {
    const leave = () => router.replace(`/login?next=${encodeURIComponent(window.location.pathname + window.location.search)}`);
    if (!session.token) { leave(); return; }
    window.addEventListener("hcm-signed-out", leave);
    // Signing out in one tab signs out the others.
    const other = (e: StorageEvent) => { if (e.key === "hcm_token" && !e.newValue) leave(); };
    window.addEventListener("storage", other);
    void (async () => refresh())();
    return () => { window.removeEventListener("hcm-signed-out", leave); window.removeEventListener("storage", other); };
  }, [refresh, router]);

  // Two-step sign-in can be required. Until it is set up, only the page that sets it up works.
  const mustSetUp = me?.mfaSetupRequired && path !== "/settings/security";
  useEffect(() => { if (mustSetUp) router.replace("/settings/security"); }, [mustSetUp, router]);

  if (error && !me && error.status !== 401) return failed(error, () => void refresh());
  if (!me || mustSetUp) return waiting;
  const can = (...anyOf: string[]) => anyOf.some((p) => me.permissions.includes(p));
  const signOut = async () => { await api.signOut(); delete document.documentElement.dataset.brand; router.replace("/login"); };
  return <SessionContext.Provider value={{ me, can, refresh, signOut }}>{children}</SessionContext.Provider>;
}

/* ---- Dark mode is a choice on this device ---- */
export const themes = {
  get dark() { return document.documentElement.dataset.theme === "dark"; },
  set(dark: boolean) {
    if (dark) document.documentElement.dataset.theme = "dark"; else delete document.documentElement.dataset.theme;
    localStorage.setItem("hcm_theme", dark ? "dark" : "light");
  },
};
