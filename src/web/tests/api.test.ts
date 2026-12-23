import { beforeEach, describe, expect, it, vi } from "vitest";
import { ApiError, api, session } from "@/lib/api";
import { fakeApi } from "./server";

beforeEach(() => { localStorage.setItem("hcm_token", "old"); localStorage.setItem("hcm_refresh", "refresh-1"); });
const fresh = { token: "new", refreshToken: "refresh-2", tenant: {}, user: {}, mfaSetupRequired: false };

describe("a token that ran out", () => {
  it("is renewed once, even when two calls need it, and both calls go again", async () => {
    const calls = fakeApi((c) => c.path === "/auth/refresh" ? { body: fresh } : c.token === "new" ? { body: { ok: c.path } } : { status: 401, body: { error: "Sign in to continue." } });
    expect(await Promise.all([api.get("/me"), api.get("/approvals/count")])).toEqual([{ ok: "/me" }, { ok: "/approvals/count" }]);
    expect(calls.filter((c) => c.path === "/auth/refresh")).toHaveLength(1);
    expect(session.refreshToken).toBe("refresh-2");
  });
  it("signs the person out when it can't be renewed", async () => {
    fakeApi(() => ({ status: 401, body: { error: "Your session has ended. Sign in again." } }));
    const out = vi.fn(); window.addEventListener("hcm-signed-out", out);
    await expect(api.get("/me")).rejects.toMatchObject({ status: 401 });
    expect(out).toHaveBeenCalledOnce(); expect(session.token).toBeNull(); expect(session.refreshToken).toBeNull();
  });
  it("keeps the person signed in when the server is only busy", async () => {
    fakeApi((c) => (c.path === "/auth/refresh" ? { status: 503 } : { status: 401 }));
    await expect(api.get("/me")).rejects.toMatchObject({ status: 503 });
    expect(session.refreshToken).toBe("refresh-1");
  });
});

describe("errors", () => {
  it("carry the API's words and the fields they belong to", async () => {
    fakeApi(() => ({ status: 400, body: { error: "Check the form.", fields: { email: "Enter an email." } } }));
    const error = await api.post("/users/invite", {}).catch((e: ApiError) => e) as ApiError;
    expect(error.message).toBe("Check the form."); expect(error.fields).toEqual({ email: "Enter an email." });
  });
  it("say when there is no connection", async () => {
    vi.stubGlobal("fetch", vi.fn(async () => { throw new TypeError("Failed to fetch"); }));
    const error = await api.get("/me").catch((e: ApiError) => e) as ApiError;
    expect(error.offline).toBe(true); expect(error.message).toMatch(/couldn’t reach the server/);
  });
});

it("signing out ends the session on the server and keeps the trusted device", async () => {
  localStorage.setItem("hcm_device", "device-1");
  const calls = fakeApi(() => ({}));
  await api.signOut();
  expect(calls[0]).toMatchObject({ path: "/auth/logout", body: { refreshToken: "refresh-1" } });
  expect(session.token).toBeNull(); expect(session.deviceToken).toBe("device-1");
});
