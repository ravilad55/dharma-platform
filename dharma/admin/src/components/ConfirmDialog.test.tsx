import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { AxiosError, AxiosHeaders, type AxiosResponse } from "axios";

import { ConfirmDialog } from "./ConfirmDialog";

function conflict() {
  const config = { headers: new AxiosHeaders() };
  const response = {
    status: 409,
    data: { code: "last_admin", detail: "Server detail that must not be shown" },
    headers: {},
    config,
    statusText: "",
  } as AxiosResponse;
  return new AxiosError("Request failed", "ERR_BAD_REQUEST", config, {}, response);
}

function renderDialog(props: Partial<Parameters<typeof ConfirmDialog>[0]> = {}) {
  const onConfirm = vi.fn();
  const onClose = vi.fn();
  render(
    <ConfirmDialog
      open
      title="Remove role?"
      description="Remove Platform administrator from Asha?"
      confirmLabel="Remove role"
      tone="danger"
      onConfirm={onConfirm}
      onClose={onClose}
      {...props}
    />,
  );
  return { onConfirm, onClose };
}

describe("ConfirmDialog", () => {
  it("is an accessible dialog that confirms or cancels", async () => {
    const user = userEvent.setup();
    const { onConfirm, onClose } = renderDialog();

    const dialog = screen.getByRole("dialog", { name: "Remove role?" });
    expect(dialog).toHaveAccessibleDescription(/Remove Platform administrator from Asha/);
    await user.click(screen.getByRole("button", { name: "Remove role" }));
    expect(onConfirm).toHaveBeenCalledOnce();
    await user.click(screen.getByRole("button", { name: "Cancel" }));
    expect(onClose).toHaveBeenCalledOnce();
  });

  it("starts on the button that changes nothing when asked to", async () => {
    const { onConfirm, onClose } = renderDialog({ cancelLabel: "Go Back", focusCancel: true });
    expect(screen.getByRole("button", { name: "Go Back" })).toHaveFocus();
    await userEvent.setup().keyboard("{Enter}");
    expect(onClose).toHaveBeenCalledOnce();
    expect(onConfirm).not.toHaveBeenCalled();
  });

  it("cannot be dismissed or confirmed twice while the action runs", async () => {
    const user = userEvent.setup();
    const { onConfirm, onClose } = renderDialog({ pending: true });

    expect(screen.getByRole("button", { name: "Remove role" })).toBeDisabled();
    expect(screen.getByRole("button", { name: "Cancel" })).toBeDisabled();
    await user.keyboard("{Escape}");
    expect(onClose).not.toHaveBeenCalled();
    expect(onConfirm).not.toHaveBeenCalled();
  });

  it("shows a failure as a safe message inside the dialog", () => {
    renderDialog({ error: conflict() });
    expect(screen.getByRole("alert")).toHaveTextContent(
      "At least one active administrator must remain.",
    );
    expect(screen.queryByText(/Server detail/)).toBeNull();
  });
});
