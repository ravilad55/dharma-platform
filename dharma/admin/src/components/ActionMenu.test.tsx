import { getContrastRatio, ThemeProvider } from "@mui/material/styles";
import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { useState } from "react";

import { theme } from "@/theme/theme";

import { ActionMenu } from "./ActionMenu";
import { ConfirmDialog } from "./ConfirmDialog";

const button = () => screen.getByRole("button", { name: "Actions for Ganesh Pooja Mart" });

describe("ActionMenu", () => {
  it("opens a named menu from the keyboard and runs the chosen action once, closing the menu", async () => {
    const user = userEvent.setup();
    const onEdit = vi.fn();
    const onDeactivate = vi.fn();
    render(
      <ActionMenu
        label="Actions for Ganesh Pooja Mart"
        items={[
          { label: "Edit profile", onSelect: onEdit },
          { label: "Deactivate", onSelect: onDeactivate, danger: true },
        ]}
      />,
    );
    expect(button()).toHaveAttribute("aria-haspopup", "menu");
    expect(screen.queryByRole("menu")).toBeNull();

    await user.tab();
    expect(button()).toHaveFocus();
    await user.keyboard("{Enter}");
    expect(screen.getByRole("menu", { name: "Actions for Ganesh Pooja Mart" })).toBeInTheDocument();
    expect(screen.getByRole("menuitem", { name: "Edit profile" })).toHaveFocus();

    await user.keyboard("{ArrowDown}{Enter}");
    expect(onDeactivate).toHaveBeenCalledOnce();
    expect(onEdit).not.toHaveBeenCalled();
    await waitFor(() => expect(screen.queryByRole("menu")).toBeNull());
    expect(button()).toHaveFocus();
  });

  it("gets focus back when a dialog opened by an action closes", async () => {
    const user = userEvent.setup();
    function Example() {
      const [open, setOpen] = useState(false);
      return (
        <>
          <ActionMenu
            label="Actions for Ganesh Pooja Mart"
            items={[{ label: "Deactivate", onSelect: () => setOpen(true) }]}
          />
          <ConfirmDialog
            open={open}
            title="Deactivate shop?"
            description="Customers will not see it."
            confirmLabel="Deactivate"
            onConfirm={() => setOpen(false)}
            onClose={() => setOpen(false)}
          />
        </>
      );
    }
    render(<Example />);

    await user.click(button());
    await user.click(screen.getByRole("menuitem", { name: "Deactivate" }));
    expect(screen.getByRole("dialog", { name: "Deactivate shop?" })).toBeInTheDocument();
    await user.keyboard("{Escape}");
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(button()).toHaveFocus();
  });

  it("keeps the red of a dangerous action readable while it has the keyboard focus", async () => {
    const user = userEvent.setup();
    render(
      <ThemeProvider theme={theme}>
        <ActionMenu
          label="Actions for Ganesh Pooja Mart"
          items={[{ label: "Deactivate", onSelect: () => {}, danger: true }]}
        />
      </ThemeProvider>,
    );
    await user.click(button());
    const text = getComputedStyle(screen.getByRole("menuitem", { name: "Deactivate" })).color;
    // MUI marks the focused item with 12% black, which is this grey on the white menu.
    expect(getContrastRatio(text, "#E0E0E0")).toBeGreaterThanOrEqual(4.5);
  });

  it("cannot be opened while disabled", () => {
    render(<ActionMenu label="Actions for Ganesh Pooja Mart" items={[]} disabled />);
    expect(button()).toBeDisabled();
  });
});
