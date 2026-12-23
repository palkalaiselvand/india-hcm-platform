import "./globals.css";
import type { Metadata, Viewport } from "next";
import { Anek_Latin } from "next/font/google";
import type { ReactNode } from "react";

const anek = Anek_Latin({ subsets: ["latin", "latin-ext"], axes: ["wdth"], display: "swap", variable: "--font-anek" });

export const metadata: Metadata = {
  title: { default: "India HCM", template: "%s | India HCM" },
  description: "Leave, attendance, salaries and Indian payroll taxes in one place.",
  manifest: "/manifest.json",
};
export const viewport: Viewport = { themeColor: "#0a2e2b", width: "device-width", initialScale: 1, viewportFit: "cover" };

// Runs before the first paint, so a dark screen never flashes white.
const BEFORE_PAINT = `try{if(localStorage.getItem("hcm_theme")==="dark")document.documentElement.dataset.theme="dark"}catch{}
if("serviceWorker"in navigator)navigator.serviceWorker.register("/sw.js").catch(()=>{})`;

export default function RootLayout({ children }: { children: ReactNode }) {
  return (
    <html lang="en-IN" className={anek.variable} suppressHydrationWarning>
      <body><script dangerouslySetInnerHTML={{ __html: BEFORE_PAINT }} />{children}</body>
    </html>
  );
}
