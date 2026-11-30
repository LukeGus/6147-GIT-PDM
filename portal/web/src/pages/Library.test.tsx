import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { LibraryItem } from "../api/types";
import { LibraryPage, matches } from "./Library";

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

function show() {
  vi.stubGlobal("fetch", vi.fn(async () => new Response(JSON.stringify(items), { status: 200, headers: { "content-type": "application/json" } })));
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <MemoryRouter initialEntries={["/library"]}>
        <LibraryPage />
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

afterEach(() => vi.unstubAllGlobals());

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
});
