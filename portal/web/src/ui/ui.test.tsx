import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { Pencil } from "lucide-react";
import { useState } from "react";
import { describe, expect, it } from "vitest";
import { Button, CheckoutBadge, Dialog, EmptyState, FileStateBadge, Tabs } from "./index";

describe("ui", () => {
  it("gives icon only buttons a name and a tooltip", () => {
    render(<Button iconOnly icon={Pencil} label="Edit the part" />);
    const b = screen.getByRole("button", { name: "Edit the part" });
    expect(b).toHaveAttribute("title", "Edit the part");
  });

  it("says file states in plain words", () => {
    const { rerender } = render(<FileStateBadge file={{ state: "Released", revision: "B", deleted: false }} />);
    expect(screen.getByText("Released, rev B")).toBeInTheDocument();
    rerender(<FileStateBadge file={{ state: "Revising", revision: "B", deleted: false }} revisingBy="sam" />);
    expect(screen.getByText("Being revised by sam")).toBeInTheDocument();
    rerender(<FileStateBadge file={{ state: "WorkInProgress", revision: null, deleted: false }} />);
    expect(screen.getByText("Work in progress")).toBeInTheDocument();
  });

  it("says who has a file checked out", () => {
    const { rerender } = render(<CheckoutBadge owner="cayden" me="cayden" />);
    expect(screen.getByText("Checked out by you")).toBeInTheDocument();
    rerender(<CheckoutBadge owner="sam" me="cayden" />);
    expect(screen.getByText("Checked out by sam")).toBeInTheDocument();
  });

  it("moves between tabs with the arrow keys", async () => {
    function T() {
      const [v, setV] = useState<"a" | "b" | "c">("a");
      return (
        <Tabs
          label="t"
          value={v}
          onChange={setV}
          tabs={[
            { id: "a", label: "One" },
            { id: "b", label: "Two" },
            { id: "c", label: "Three" },
          ]}
        />
      );
    }
    render(<T />);
    screen.getByRole("tab", { name: "One" }).focus();
    await userEvent.keyboard("{ArrowRight}");
    expect(screen.getByRole("tab", { name: "Two" })).toHaveAttribute("aria-selected", "true");
    await userEvent.keyboard("{ArrowLeft}{ArrowLeft}");
    expect(screen.getByRole("tab", { name: "Three" })).toHaveAttribute("aria-selected", "true");
  });

  it("shows an empty state with why and what to do", () => {
    render(
      <EmptyState icon={Pencil} title="Nothing here">
        Do this next.
      </EmptyState>,
    );
    expect(screen.getByText("Nothing here")).toBeInTheDocument();
    expect(screen.getByText("Do this next.")).toBeInTheDocument();
  });

  it("shows dialog content only while open", () => {
    HTMLDialogElement.prototype.showModal ??= function (this: HTMLDialogElement) {
      this.open = true;
    };
    HTMLDialogElement.prototype.close ??= function (this: HTMLDialogElement) {
      this.open = false;
    };
    const { rerender } = render(
      <Dialog open={false} title="Break it?" onClose={() => {}}>
        Body
      </Dialog>,
    );
    expect(screen.queryByText("Body")).toBeNull();
    rerender(
      <Dialog open title="Break it?" onClose={() => {}}>
        Body
      </Dialog>,
    );
    expect(screen.getByText("Body")).toBeInTheDocument();
  });
});
