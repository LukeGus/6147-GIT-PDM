import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, render, screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { LibraryItem } from "../api/types";
import { LibraryPage, matches, recentIds, rememberPart } from "./Library";

function item(id: number, name: string, group: string, category: string, vendor: string | null, vendorPn: string | null): LibraryItem {
  return {
    file: { id, repo: "vault", path: `Library/${group}/${category}/${name}.SLDPRT`, name: `${name}.SLDPRT`, kind: "part",
      number: `6147-27-LB-${String(id).padStart(4, "0")}`, description: name, state: "Released", revision: "A", deleted: false,
      updatedAt: "2026-11-29T00:00:00Z" },
    group, category, name, vendor, vendorPn, material: null, source: vendor ? "https://vendor.example/p" : null, previewOid: null,
  };
}

const items = [
  item(1, "Kraken X60", "Electronics", "Motors", "CTRE", "WCP-0940"),
  item(2, "NEO Vortex", "Electronics", "Motors", "REV Robotics", "REV-21-1652"),
  item(3, "10-32 Hex Nut", "Hardware", "Nuts and washers", null, "LB-NUT-1032"),
];

const json = (v: unknown, status = 200) => new Response(JSON.stringify(v), { status, headers: { "content-type": "application/json" } });

function show(calls: { url: string; method: string; body: unknown }[] = []) {
  vi.stubGlobal("fetch", vi.fn(async (url: string, init?: RequestInit) => {
    const method = init?.method ?? "GET";
    calls.push({ url, method, body: init?.body });
    if (url.startsWith("/api/library/categories")) return json(["Electronics/Motors", "Hardware/Screws"]);
    if (url.startsWith("/api/library/requests") && method === "GET") return json([
      { id: 7, status: "failed", vendor: "WCP", vendorPn: "WCP-0100", name: "Hex Hub", category: "Motion/Shafts and hubs", material: null,
        sourcePage: null, url: null, fileName: "hub.step", fileSize: 10, requestedBy: "sam", requestedAt: "2026-11-29T00:00:00Z",
        claimedBy: "luke", claimedAt: null, resultPath: null, error: "The part has no geometry.", finishedAt: null },
    ]);
    if (url.startsWith("/api/library/requests") && method === "POST") return json({ id: 9, status: "upload" });
    if (url.startsWith("/api/library/requests/9/file")) return json({ id: 9, status: "waiting" });
    if (url.startsWith("/api/me")) return json({ login: "sam", fullName: "Sam", team: true, admin: false, canWork: true });
    return json(items);
  }));
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <MemoryRouter initialEntries={["/library"]}>
        <LibraryPage />
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  localStorage.clear();
});

describe("library page", () => {
  it("matches every word against name, vendor and part number", () => {
    expect(matches(items[0], "kraken ctre")).toBe(true);
    expect(matches(items[0], "wcp-0940")).toBe(true);
    expect(matches(items[0], "kraken rev")).toBe(false);
  });

  it("lists categories with counts and filters by search, category and vendor", async () => {
    show();
    const grid = await screen.findByRole("list", { name: "Parts" });
    expect(within(grid).getAllByRole("listitem")).toHaveLength(3);
    const side = screen.getByRole("navigation", { name: "Categories" });
    await userEvent.click(within(side).getByRole("button", { name: /Nuts and washers/ }));
    expect(within(grid).getAllByRole("listitem")).toHaveLength(1);
    await userEvent.click(within(side).getByRole("button", { name: /All parts/ }));
    await userEvent.selectOptions(screen.getByRole("combobox", { name: "Vendor" }), "CTRE");
    expect(within(grid).getByText("Kraken X60")).toBeInTheDocument();
    expect(within(grid).queryByText("NEO Vortex")).toBeNull();
    await userEvent.selectOptions(screen.getByRole("combobox", { name: "Vendor" }), "");
    await userEvent.type(screen.getByRole("searchbox", { name: "Search the library" }), "vortex");
    expect(within(grid).getAllByRole("listitem")).toHaveLength(1);
    expect(screen.getByRole("link", { name: "Vendor page for NEO Vortex" })).toHaveAttribute("href", "https://vendor.example/p");
  });

  it("shows requests that are not in the library yet", async () => {
    show();
    const list = await screen.findByRole("list", { name: "Waiting to be added" });
    expect(within(list).getByText("Hex Hub")).toBeInTheDocument();
    expect(within(list).getByText(/Could not be made: The part has no geometry/)).toBeInTheDocument();
    expect(within(list).getByRole("button", { name: "Try Hex Hub again" })).toBeInTheDocument();
  });

  it("sends a new part with its STEP file", async () => {
    HTMLDialogElement.prototype.showModal ??= function (this: HTMLDialogElement) {
      this.open = true;
    };
    HTMLDialogElement.prototype.close ??= function (this: HTMLDialogElement) {
      this.open = false;
    };
    const calls: { url: string; method: string; body: unknown }[] = [];
    show(calls);
    await userEvent.click(await screen.findByRole("button", { name: "Add a part" }));
    const dlg = within(document.querySelector("dialog") as HTMLElement);
    const input = document.querySelector("dialog input[type=file]") as HTMLInputElement;
    await userEvent.upload(input, new File(["ISO-10303-21;"], "kraken.step"));
    await userEvent.type(dlg.getByLabelText("Vendor"), "CTRE");
    await userEvent.type(dlg.getByLabelText(/Vendor part number/), "WCP-0940");
    await userEvent.type(dlg.getByLabelText(/^Name/), "Kraken X60");
    await dlg.findByRole("option", { name: "Electronics, Motors" });
    await userEvent.selectOptions(dlg.getByLabelText("Category"), "Electronics/Motors");
    await userEvent.click(dlg.getByRole("button", { name: "Add part" }));
    await vi.waitFor(() => expect(calls.some((c) => c.method === "PUT")).toBe(true));
    const post = calls.find((c) => c.method === "POST")!;
    expect(JSON.parse(String(post.body))).toMatchObject({ vendor: "CTRE", vendorPn: "WCP-0940", name: "Kraken X60", category: "Electronics/Motors", url: null });
    expect(calls.find((c) => c.method === "PUT")!.url).toBe("/api/library/requests/9/file?name=kraken.step");
  });

  it("keeps recent parts in this browser", async () => {
    rememberPart(1);
    rememberPart(3);
    rememberPart(1);
    expect(recentIds()).toEqual([1, 3]);
    show();
    const side = await screen.findByRole("navigation", { name: "Categories" });
    await userEvent.click(await within(side).findByRole("button", { name: /Recent/ }));
    const grid = screen.getByRole("list", { name: "Parts" });
    expect(within(grid).getAllByRole("listitem")).toHaveLength(2);
  });
});
