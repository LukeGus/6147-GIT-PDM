import { afterEach, describe, expect, it, vi } from "vitest";
import { api, ApiError, setRepo, withRepo } from "./client";

function reply(status: number, body: unknown, type = "application/json") {
  return new Response(body == null ? null : typeof body === "string" ? body : JSON.stringify(body), {
    status,
    headers: { "Content-Type": type },
  });
}

afterEach(() => {
  vi.unstubAllGlobals();
  setRepo(null);
});

describe("api client", () => {
  it("sends the CSRF header on changes but not on reads", async () => {
    const f = vi.fn(async (_url: string, _init: RequestInit) => reply(200, { ok: true }));
    vi.stubGlobal("fetch", f);
    await api("/me");
    await api("/numbers", { method: "POST", json: { a: 1 } });
    const [, read] = f.mock.calls[0];
    const [url, write] = f.mock.calls[1];
    expect(new Headers(read.headers).has("X-Pdm-Csrf")).toBe(false);
    expect(url).toBe("/api/numbers");
    expect(new Headers(write.headers).get("X-Pdm-Csrf")).toBe("1");
    expect(new Headers(write.headers).get("Content-Type")).toBe("application/json");
    expect(write.body).toBe('{"a":1}');
  });

  it("shows the server's own words for errors", async () => {
    vi.stubGlobal("fetch", vi.fn(async () => reply(409, { detail: "That user name is taken. Pick another one." })));
    await expect(api("/admin/users", { method: "POST" })).rejects.toThrow("That user name is taken. Pick another one.");
  });

  it("explains a server that is down", async () => {
    vi.stubGlobal("fetch", vi.fn(async () => reply(502, "Bad gateway", "text/plain")));
    await expect(api("/me")).rejects.toThrow("The server is not answering right now");
  });

  it("explains a network failure", async () => {
    vi.stubGlobal(
      "fetch",
      vi.fn(async () => {
        throw new TypeError("fetch failed");
      }),
    );
    const err = await api("/me").catch((e: unknown) => e);
    expect(err).toBeInstanceOf(ApiError);
    expect((err as ApiError).message).toContain("internet connection");
  });

  it("sends people to sign in on 401", async () => {
    const assign = vi.fn();
    vi.stubGlobal("location", { ...window.location, assign, pathname: "/files/4", search: "" });
    vi.stubGlobal("fetch", vi.fn(async () => reply(401, null)));
    await expect(api("/me")).rejects.toBeInstanceOf(ApiError);
    expect(assign).toHaveBeenCalledWith("/api/auth/login?returnUrl=%2Ffiles%2F4");
  });

  it("adds the repo only when an admin picked test data", () => {
    expect(withRepo("/locks")).toBe("/locks");
    setRepo("pdm-portal-test");
    expect(withRepo("/locks")).toBe("/locks?repo=pdm-portal-test");
    expect(withRepo("/activity?limit=5")).toBe("/activity?limit=5&repo=pdm-portal-test");
  });
});
