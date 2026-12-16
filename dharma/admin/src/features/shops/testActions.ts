import { screen } from "@testing-library/react";
import type { UserEvent } from "@testing-library/user-event";

/** Chooses an action from a shop's menu in the list, once the list has loaded. */
export async function chooseRowAction(user: UserEvent, shopName: string, action: string) {
  await user.click(await screen.findByRole("button", { name: `Actions for ${shopName}` }));
  await user.click(screen.getByRole("menuitem", { name: action }));
}
