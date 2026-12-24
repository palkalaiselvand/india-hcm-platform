/** Addresses from before the redesign, so bookmarks and old notifications still work. */
const MOVED = { "/employees": "/people", "/employees/import": "/people/import", "/recruitment": "/hiring", "/performance": "/goals", "/marketplace": "/integrations", "/me": "/my-pay" };

/** @type {import('next').NextConfig} */
const config = {
  poweredByHeader: false,
  agentRules: false, // the rules for this app are in the CLAUDE.md at the top of the repository
  experimental: { agentUpgrade: false },
  redirects: async () => Object.entries(MOVED).map(([source, destination]) => ({ source, destination, permanent: false })),
  headers: async () => [{
    source: "/:path*",
    headers: [
      { key: "X-Content-Type-Options", value: "nosniff" }, { key: "X-Frame-Options", value: "DENY" }, { key: "Referrer-Policy", value: "no-referrer" },
      { key: "Permissions-Policy", value: "camera=(), microphone=(), geolocation=()" },
    ],
  }],
};
export default config;
