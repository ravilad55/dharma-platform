import { act, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";

import { renderRoutes } from "@/test/render";

import { authApi } from "./api";
import { useAuth } from "./authContext";
import { getSessionTokens, notifySessionExpired } from "./session";
import type { AuthSession } from "./types";

vi.mock("./api", () => ({
  authApi: { requestOtp: vi.fn(), verifyOtp: vi.fn(), getCurrentUser: vi.fn(), logout: vi.fn() },
}));

const adminSession: AuthSession = {
  user: { id: "u1", displayName: "Asha", scope: "ADMIN", sessionId: "s1", roles: ["ADMIN"] },
  accessToken: "access",
  accessTokenExpiresAtUtc: "",
  refreshToken: "refresh",
  refreshTokenExpiresAtUtc: "",
  sessionId: "s1",
  tokenType: "Bearer",
};

function Probe() {
  const { status, signOutReason, completeSignIn, signOut } = useAuth();
  return (
    <>
      <p>status:{status}</p>
      <p>reason:{signOutReason ?? "none"}</p>
      <button onClick={() => void completeSignIn(adminSession)}>sign in</button>
      <button onClick={() => void signOut()}>sign out</button>
    </>
  );
}

function renderProbe() {
  vi.mocked(authApi.getCurrentUser).mockResolvedValue(adminSession.user);
  vi.mocked(authApi.logout).mockResolvedValue();
  return renderRoutes([{ path: "/", element: <Probe /> }]);
}

describe("AuthProvider", () => {
  it("signs out through the API and clears tokens and cached data", async () => {
    const user = userEvent.setup();
    const { queryClient } = renderProbe();
    await user.click(screen.getByRole("button", { name: "sign in" }));
    expect(await screen.findByText("status:authenticated")).toBeInTheDocument();
    queryClient.setQueryData(["catalog", "categories"], [{ id: "c1" }]);

    await user.click(screen.getByRole("button", { name: "sign out" }));

    expect(await screen.findByText("status:anonymous")).toBeInTheDocument();
    expect(authApi.logout).toHaveBeenCalledWith("s1");
    expect(getSessionTokens()).toBeNull();
    expect(queryClient.getQueryData(["catalog", "categories"])).toBeUndefined();
  });

  it("returns to anonymous with a reason when the session expires", async () => {
    const user = userEvent.setup();
    renderProbe();
    await user.click(screen.getByRole("button", { name: "sign in" }));
    await screen.findByText("status:authenticated");

    act(() => notifySessionExpired());

    expect(screen.getByText("status:anonymous")).toBeInTheDocument();
    expect(screen.getByText("reason:expired")).toBeInTheDocument();
  });
});
