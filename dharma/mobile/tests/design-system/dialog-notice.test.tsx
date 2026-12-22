import React from "react";
import { fireEvent, render } from "@testing-library/react-native";
import { Modal } from "react-native";

import { ConfirmDialog, Notice } from "../../src/design-system";

const dialog = (extra: Partial<React.ComponentProps<typeof ConfirmDialog>> = {}) => {
  const onConfirm = jest.fn();
  const onCancel = jest.fn();
  return { onConfirm, onCancel, element: <ConfirmDialog visible title="Clear your cart?" message="All products go." confirmLabel="Yes" cancelLabel="Keep" onConfirm={onConfirm} onCancel={onCancel} {...extra} /> };
};

describe("ConfirmDialog", () => {
  it("shows nothing until it is asked for", async () => {
    const screen = await render(dialog({ visible: false }).element);
    expect(screen.queryByText("Clear your cart?")).toBeNull();
  });

  it("does what the pressed button says", async () => {
    const { element, onConfirm, onCancel } = dialog();
    const screen = await render(element);
    expect(screen.getByRole("header")).toHaveTextContent("Clear your cart?");
    await fireEvent.press(screen.getByText("Keep"));
    expect([onConfirm.mock.calls.length, onCancel.mock.calls.length]).toEqual([0, 1]);
    await fireEvent.press(screen.getByText("Yes"));
    expect([onConfirm.mock.calls.length, onCancel.mock.calls.length]).toEqual([1, 1]);
  });

  it.each([[false, 1], [true, 0]])("while busy is %s, the back button of the phone cancels %s times", async (busy, times) => {
    const { element, onConfirm, onCancel } = dialog({ busy });
    // The back button is handled by Modal; React Native calls this.
    const modal = (ConfirmDialog(element.props) as React.ReactElement<React.ComponentProps<typeof Modal>>).props;
    modal.onRequestClose?.({} as never);
    expect(onCancel).toHaveBeenCalledTimes(times);
    expect(onConfirm).not.toHaveBeenCalled();
  });
});

describe("Notice", () => {
  it.each(["error", "warning", "success"] as const)("announces a message of the kind %s", async (tone) => {
    const screen = await render(<Notice tone={tone} message="Something happened" testID="notice" />);
    expect(screen.getByRole("alert")).toHaveTextContent("Something happened");
  });
});
