/** Calls to the API: the bearer token, one shared token refresh, and errors in words people can act on. */
const API = process.env.NEXT_PUBLIC_API_URL ?? "http://localhost:5000";
const TOKEN = "hcm_token";
const REFRESH = "hcm_refresh";
const DEVICE = "hcm_device";

export class ApiError extends Error {
  constructor(message: string, readonly status: number, readonly fields: Record<string, string> = {}, readonly data: Record<string, unknown> = {}) {
    super(message);
  }
  get offline() { return this.status === 0; }
}

export type SignInResult = {
  token: string; refreshToken: string; deviceToken?: string | null;
  tenant: { id: string; name: string; slug: string; plan: string };
  user: { id: string; name: string; email: string; roles: string[] };
  mfaSetupRequired: boolean;
};

export const session = {
  get token() { return typeof window === "undefined" ? null : localStorage.getItem(TOKEN); },
  get refreshToken() { return localStorage.getItem(REFRESH); },
  get deviceToken() { return localStorage.getItem(DEVICE); },
  save(result: SignInResult) {
    localStorage.setItem(TOKEN, result.token);
    localStorage.setItem(REFRESH, result.refreshToken);
    if (result.deviceToken) localStorage.setItem(DEVICE, result.deviceToken);
  },
  /** Keeps the trusted-device token, so signing out does not ask for a code next time on this device. */
  clear() { localStorage.removeItem(TOKEN); localStorage.removeItem(REFRESH); },
};

async function send(method: string, path: string, body?: unknown): Promise<Response> {
  const token = session.token;
  const headers: Record<string, string> = token ? { Authorization: `Bearer ${token}` } : {};
  if (body !== undefined) headers["Content-Type"] = typeof body === "string" ? "text/csv" : "application/json";
  try {
    return await fetch(`${API}/api/v1${path}`, { method, headers, body: body === undefined || typeof body === "string" ? body as string | undefined : JSON.stringify(body) });
  } catch {
    throw new ApiError(typeof navigator !== "undefined" && !navigator.onLine ? "You’re offline. Try again when you’re connected." : "We couldn’t reach the server. Try again in a moment.", 0);
  }
}

/** Two tabs, or two calls at once, must not both use the same refresh token: the second one would be signed out. */
let renewing: Promise<boolean> | null = null;
function renew(usedToken: string): Promise<boolean> {
  renewing ??= renewOnce(usedToken).finally(() => { renewing = null; });
  return renewing;
}
async function renewOnce(usedToken: string): Promise<boolean> {
  const work = async () => {
    if (session.token && session.token !== usedToken) return true;
    const refreshToken = session.refreshToken;
    if (!refreshToken) return false;
    const response = await send("POST", "/auth/refresh", { refreshToken });
    if (response.status === 401) return false;
    if (!response.ok) throw await failure(response);
    session.save(await response.json());
    return true;
  };
  // The lock keeps other tabs waiting. Browsers offer it only on https and localhost.
  return navigator.locks ? await navigator.locks.request("hcm-refresh", work) : work();
}

async function failure(response: Response): Promise<ApiError> {
  const data = await response.json().catch(() => ({})) as { error?: string; fields?: Record<string, string> };
  const message = data.error ?? (response.status === 429 ? "Too many tries. Wait a minute and try again." : "Something went wrong on our side. Try again in a minute.");
  return new ApiError(message, response.status, data.fields, data);
}

async function call(method: string, path: string, body?: unknown): Promise<Response> {
  const used = session.token;
  let response = await send(method, path, body);
  if (response.status === 401 && used && !path.startsWith("/auth/")) {
    if (await renew(used)) response = await send(method, path, body);
    if (response.status === 401) {
      session.clear();
      window.dispatchEvent(new Event("hcm-signed-out"));
    }
  }
  if (!response.ok) throw await failure(response);
  return response;
}

async function json<T>(method: string, path: string, body?: unknown): Promise<T> {
  const text = await (await call(method, path, body)).text();
  return (text ? JSON.parse(text) : undefined) as T;
}

export const api = {
  get: <T>(path: string) => json<T>("GET", path),
  post: <T = unknown>(path: string, body?: unknown) => json<T>("POST", path, body ?? {}),
  put: <T = unknown>(path: string, body: unknown) => json<T>("PUT", path, body),
  remove: (path: string) => json("DELETE", path),
  /** Saves a file from the API. Files need the token too, so a plain link cannot fetch them. */
  async download(path: string, fallbackName: string) {
    const response = await call("GET", path);
    const name = /filename="?([^";]+)"?/.exec(response.headers.get("Content-Disposition") ?? "")?.[1] ?? fallbackName;
    saveFile(await response.blob(), name);
  },
  async signIn(body: { tenantSlug: string; email: string; password: string; mfaCode?: string; trustDevice?: boolean }) {
    const result = await json<SignInResult>("POST", "/auth/login", { ...body, deviceToken: session.deviceToken });
    session.save(result);
    return result;
  },
  async signOut() {
    const refreshToken = session.refreshToken;
    session.clear();
    if (refreshToken) await send("POST", "/auth/logout", { refreshToken }).catch(() => undefined);
  },
  ssoUrl: (workspace: string) => `${API}/api/v1/auth/sso/${encodeURIComponent(workspace)}/login`,
};

export function saveFile(content: Blob, name: string) {
  const url = URL.createObjectURL(content);
  const link = document.createElement("a");
  link.href = url; link.download = name; link.click();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
}

export function query(values: Record<string, string | number | undefined>) {
  const pairs = Object.entries(values).filter(([, v]) => v !== undefined && v !== "").map(([k, v]) => [k, String(v)]);
  return pairs.length ? `?${new URLSearchParams(pairs)}` : "";
}
