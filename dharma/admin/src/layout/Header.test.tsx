import { screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";

import { AuthContext, useAuth } from "@/features/auth/authContext";
import { PortalRole } from "@/features/auth/roles";
import { renderAsSignedIn } from "@/test/render";

import { Header } from "./Header";

/** The header for a user with the given name; everything else comes from `renderAsSignedIn`. */
function HeaderFor({ displayName }: { displayName: string | null }) {
  const auth = useAuth();
  const user = auth.user ? { ...auth.user, displayName } : null;
  return (
    <AuthContext.Provider value={{ ...auth, user }}>
      <Header onOpenNavigation={() => {}} />
    </AuthContext.Provider>
  );
}

describe("Header", () => {
  // WCAG 2.5.3: people who speak what they see ("click AA") must reach the button.
  it.each([
    { displayName: "Asha Admin", initials: "AA" },
    { displayName: "ravi kumar lad", initials: "RK" },
    { displayName: "Meera", initials: "M" },
    { displayName: null, initials: "A" },
  ])("names the account button after the initials it shows: $initials", (user) => {
    renderAsSignedIn(<HeaderFor displayName={user.displayName} />, [PortalRole.Admin]);

    const button = screen.getByRole("button", { name: /account menu/i });
    expect(button).toHaveTextContent(new RegExp(`^${user.initials}$`));
    expect(button).toHaveAccessibleName(`${user.initials}, account menu`);
  });

  it("opens the account menu with the keyboard and gives the focus back when it closes", async () => {
    const keyboard = userEvent.setup();
    renderAsSignedIn(<Header onOpenNavigation={() => {}} />, [PortalRole.Admin]);
    const button = screen.getByRole("button", { name: "AA, account menu" });
    expect(button).toHaveAttribute("aria-haspopup", "menu");

    await keyboard.tab();
    expect(button).toHaveFocus();
    await keyboard.keyboard("{Enter}");
    expect(await screen.findByRole("menuitem", { name: "Sign out" })).toHaveFocus();
    expect(screen.getByText("Asha Admin")).toBeVisible();

    await keyboard.keyboard("{Escape}");
    await waitFor(() => expect(screen.queryByRole("menu")).not.toBeInTheDocument());
    expect(button).toHaveFocus();
  });

  it("signs out from the account menu", async () => {
    const user = userEvent.setup();
    const { auth, router } = renderAsSignedIn(<Header onOpenNavigation={() => {}} />, [
      PortalRole.Admin,
    ]);

    await user.click(screen.getByRole("button", { name: "AA, account menu" }));
    await user.click(await screen.findByRole("menuitem", { name: "Sign out" }));

    await waitFor(() => expect(router.state.location.pathname).toBe("/login"));
    expect(auth.signOut).toHaveBeenCalledOnce();
  });
});
