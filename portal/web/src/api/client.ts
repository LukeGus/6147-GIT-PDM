// Small fetch wrapper for the portal API. Cookie sign in, CSRF header on changes, plain error messages.

export class ApiError extends Error {
  status: number;
  constructor(status: number, message: string) {
    super(message);
    this.status = status;
  }
}

let repo: string | null = null;

// Admins can look at another indexed repo (the test data). Everyone else always sees the vault.
export function setRepo(r: string | null) {
  repo = r;
}

export function currentRepo() {
  return repo;
}

// Adds ?repo= for list endpoints that take it.
export function withRepo(path: string) {
  if (!repo) return path;
  return path + (path.includes("?") ? "&" : "?") + "repo=" + encodeURIComponent(repo);
}

export function signInUrl(returnTo = location.pathname + location.search) {
  return "/api/auth/login?returnUrl=" + encodeURIComponent(returnTo);
}

export async function messageFrom(res: Response): Promise<string> {
  try {
    const body = await res.json();
    if (body && typeof body.detail === "string" && body.detail) return body.detail;
    if (body && typeof body.title === "string" && body.title) return body.title;
  } catch {
    // Not JSON.
  }
  if (res.status === 502 || res.status === 503 || res.status === 504)
    return "The server is not answering right now. Wait a minute and try again.";
  return `The server said ${res.status}. Try again, and tell an admin if it keeps happening.`;
}

export async function api<T>(path: string, init: RequestInit & { json?: unknown } = {}): Promise<T> {
  const method = (init.method ?? "GET").toUpperCase();
  const headers = new Headers(init.headers);
  headers.set("Accept", "application/json");
  if (method !== "GET" && method !== "HEAD") headers.set("X-Pdm-Csrf", "1");
  let body = init.body;
  if (init.json !== undefined) {
    headers.set("Content-Type", "application/json");
    body = JSON.stringify(init.json);
  }
  let res: Response;
  try {
    res = await fetch("/api" + path, { ...init, method, headers, body, credentials: "same-origin" });
  } catch {
    throw new ApiError(0, "Could not reach the server. Check your internet connection, then try again.");
  }
  if (res.status === 401) {
    location.assign(signInUrl());
    throw new ApiError(401, "Signing you in again.");
  }
  if (!res.ok) throw new ApiError(res.status, await messageFrom(res));
  if (res.status === 204) return undefined as T;
  const type = res.headers.get("Content-Type") ?? "";
  return (type.includes("json") ? await res.json() : await res.text()) as T;
}
