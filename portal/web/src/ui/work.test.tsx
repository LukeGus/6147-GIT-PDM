import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import { editDownload } from "../work/Actions";
import { DropZone, Menu } from "./index";

describe("website work", () => {
  it("hands picked files to the drop zone", async () => {
    const onFiles = vi.fn();
    render(<DropZone title="Drop your saved files here" onFiles={onFiles} />);
    const input = document.querySelector("input[type=file]") as HTMLInputElement;
    await userEvent.upload(input, new File(["x"], "Bracket.SLDPRT"));
    expect(onFiles).toHaveBeenCalledWith([expect.objectContaining({ name: "Bracket.SLDPRT" })]);
    expect(screen.getByText("Pick files")).toBeInTheDocument();
  });

  it("opens the More menu, runs an item and closes", async () => {
    const copy = vi.fn();
    render(<Menu label="More" items={[{ label: "Make a copy", onSelect: copy }, { label: "Delete file", onSelect: () => {}, disabled: true }]} />);
    expect(screen.queryByRole("menu")).toBeNull();
    await userEvent.click(screen.getByRole("button", { name: "More" }));
    expect(screen.getByRole("menuitem", { name: "Delete file" })).toBeDisabled();
    await userEvent.click(screen.getByRole("menuitem", { name: "Make a copy" }));
    expect(copy).toHaveBeenCalled();
    expect(screen.queryByRole("menu")).toBeNull();
  });

  it("downloads assemblies and drawings with what they use", () => {
    expect(editDownload({ id: 1, name: "a", kind: "part" }).href).toBe("/api/files/1/download");
    expect(editDownload({ id: 2, name: "b", kind: "assembly" }).href).toBe("/api/files/2/download-set");
    expect(editDownload({ id: 3, name: "c", kind: "drawing" }).href).toBe("/api/files/3/download-set");
  });
});
