import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, render, screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter, Route, Routes } from "react-router";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { Tree, TreeOverview } from "../api/types";
import { BrowsePage, recentFolders, rememberFolder } from "./Browse";

const folder = (path: string, files = 0, checkedOut = 0, lastBy: string | null = null) =>
  ({ path, files, checkedOut, lastAt: lastBy ? "2026-11-29T00:00:00Z" : null, lastBy });

const overview: TreeOverview = {
  season: 2027,
  subsystems: [
    { code: "RB", name: "Main Assembly", path: "2027/Robot/Main Assembly" },
    { code: "DT", name: "Drivetrain", path: "2027/Robot/Drivetrain" },
    { code: "IN", name: "Intake", path: "2027/Robot/Intake" },
  ],
  folders: [
    folder("00 Templates", 6), folder("2027", 20, 2, "Sam"), folder("2027/Field", 3), folder("2027/Robot", 17, 2, "Sam"),
    folder("2027/Robot/Drivetrain"), folder("2027/Robot/Intake", 16, 2, "Sam"), folder("2027/Robot/Main Assembly", 1, 0, "Ava"),
    folder("2027/Robot/Old Stuff", 0), folder("Library", 40, 0, "Luke"), folder("Library/Motion", 40, 0, "Luke"),
  ],
};

const intake: Tree = {
  path: "2027/Robot/Intake",
  folders: [],
  files: [{
    file: { id: 5, repo: "vault", path: "2027/Robot/Intake/6147-27-IN-0101 Plate.SLDPRT", name: "6147-27-IN-0101 Plate.SLDPRT", kind: "part",
      number: "6147-27-IN-0101", description: "Side Plate", state: "WorkInProgress", revision: null, deleted: false, updatedAt: "2026-11-29T00:00:00Z" },
    checkedOutBy: null, checkedOutAt: null, previewOid: null,
  }],
};

const json = (v: unknown) => new Response(JSON.stringify(v), { status: 200, headers: { "content-type": "application/json" } });

function show(at: string) {
  vi.stubGlobal("fetch", vi.fn(async (url: string) => {
    if (url.startsWith("/api/tree/overview")) return json(overview);
    if (url.startsWith("/api/tree")) return json(intake);
    if (url.startsWith("/api/me")) return json({ login: "sam", fullName: "Sam", team: true, admin: false, canWork: true });
    return json([]);
  }));
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <MemoryRouter initialEntries={[at]}>
        <Routes>
          <Route path="/browse/*" element={<BrowsePage />} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  localStorage.clear();
});

describe("browse home", () => {
  it("shows the season's subsystems first, in settings order, with their totals", async () => {
    show("/browse");
    const robot = await screen.findByRole("region", { name: "2027 Robot" });
    const tiles = within(robot).getAllByRole("link").filter((a) => a.classList.contains("tile"));
    expect(tiles.map((t) => t.querySelector("strong")?.textContent)).toEqual(["Main Assembly", "Drivetrain", "Intake", "Old Stuff"]);
    expect(tiles[2]).toHaveTextContent("16 files");
    expect(tiles[2]).toHaveTextContent("2 checked out");
    expect(tiles[2]).toHaveTextContent("Sam changed a file");
    expect(tiles[1]).toHaveTextContent("No files yet");
    expect(tiles[2]).toHaveAttribute("href", "/browse/2027/Robot/Intake");
    const season = screen.getByRole("region", { name: "2027 season" });
    expect(within(season).getByRole("link", { name: /Field/ })).toHaveAttribute("href", "/browse/2027/Field");
    const other = screen.getByRole("region", { name: "Other folders" });
    expect(within(other).getByRole("link", { name: /Library/ })).toHaveAttribute("href", "/library");
    expect(within(other).getByRole("link", { name: /00 Templates/ })).toBeInTheDocument();
  });

  it("remembers the last folders opened, newest first", async () => {
    rememberFolder("Library/Motion");
    rememberFolder("2027/Robot/Intake");
    rememberFolder("Library/Motion");
    expect(recentFolders()).toEqual(["Library/Motion", "2027/Robot/Intake"]);
    rememberFolder("Gone/Folder");
    show("/browse");
    const recent = await screen.findByRole("navigation", { name: "Recent folders" });
    expect(within(recent).getAllByRole("link").map((a) => a.textContent)).toEqual(["Motion", "Intake"]);
  });
});

describe("folder page", () => {
  it("shows the full folder tree with the current folder marked, and switches to grid", async () => {
    show("/browse/2027/Robot/Intake");
    const tree = await screen.findByRole("navigation", { name: "All folders" });
    expect(await within(tree).findByRole("link", { name: /Intake/ })).toHaveAttribute("aria-current", "page");
    expect(within(tree).queryByRole("link", { name: /Motion/ })).toBeNull();
    await userEvent.click(within(tree).getByRole("button", { name: "Open Library" }));
    expect(within(tree).getByRole("link", { name: /Motion/ })).toBeInTheDocument();
    expect(await screen.findByRole("row", { name: /Side Plate/ })).toBeInTheDocument();
    expect(recentFolders()).toEqual(["2027/Robot/Intake"]);
    await userEvent.click(screen.getByRole("button", { name: "Grid" }));
    expect(screen.getByRole("list", { name: "Folders and files" })).toHaveTextContent("Side Plate");
    expect(localStorage.getItem("pdm-browse-view")).toBe("grid");
  });
});
