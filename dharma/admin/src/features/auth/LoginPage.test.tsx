import { screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { AxiosError, AxiosHeaders, type AxiosResponse } from "axios";
import { Outlet } from "react-router";

import { renderRoutes } from "@/test/render";

import { authApi } from "./api";
import { useAuth } from "./authContext";
import { RequireAuth } from "./guards";
import { LoginPage } from "./LoginPage";
import { getSessionTokens } from "./session";
import type { AuthSession, CurrentUser } from "./types";

vi.mock("./api", () => ({
  authApi: { requestOtp: vi.fn(), verifyOtp: vi.fn(), getCurrentUser: vi.fn(), logout: vi.fn() },
}));

const challenge = {
  challengeId: "challenge-1",
  maskedPhone: "+91****10",
  expiresAtUtc: new Date(Date.now() + 300_000).toISOString(),
  resendAvailableAtUtc: new Date(Date.now() + 30_000).toISOString(),
};

function session(scope: string): AuthSession {
  const user: CurrentUser = {
    id: "user-1",
    displayName: "Asha",
    scope,
    sessionId: "session-1",
    roles: scope ? [scope] : [],
  };
  return {
    user,
    accessToken: "access",
    accessTokenExpiresAtUtc: "",
    refreshToken: "refresh",
    refreshTokenExpiresAtUtc: "",
    sessionId: "session-1",
    tokenType: "Bearer",
  };
}

function Home() {
  const { user } = useAuth();
  return <p>Signed in as {user?.displayName}</p>;
}

function renderLogin() {
  return renderRoutes(
    [
      { path: "/login", element: <LoginPage /> },
      {
        element: <RequireAuth />,
        children: [{ element: <Outlet />, children: [{ index: true, element: <Home /> }] }],
      },
    ],
    "/login",
  );
}

async function requestCode(user: ReturnType<typeof userEvent.setup>) {
  vi.mocked(authApi.requestOtp).mockResolvedValue(challenge);
  await user.type(screen.getByLabelText(/phone number/i), "+91 98765 43210");
  await user.click(screen.getByRole("button", { name: "Send verification code" }));
  return screen.findByLabelText(/verification code/i);
}

describe("LoginPage", () => {
  it("validates the phone number before calling the API", async () => {
    const user = userEvent.setup();
    renderLogin();

    await user.type(screen.getByLabelText(/phone number/i), "12345");
    await user.click(screen.getByRole("button", { name: "Send verification code" }));

    expect(await screen.findByText(/international format/i)).toBeInTheDocument();
    expect(authApi.requestOtp).not.toHaveBeenCalled();
  });

  it("signs in an ADMIN account and opens the portal", async () => {
    const user = userEvent.setup();
    vi.mocked(authApi.verifyOtp).mockResolvedValue(session("ADMIN"));
    vi.mocked(authApi.getCurrentUser).mockResolvedValue(session("ADMIN").user);
    renderLogin();

    await user.type(await requestCode(user), "123456");
    await user.click(screen.getByRole("button", { name: "Verify and sign in" }));

    expect(await screen.findByText("Signed in as Asha")).toBeInTheDocument();
    expect(authApi.requestOtp).toHaveBeenCalledWith("+919876543210");
    expect(authApi.verifyOtp).toHaveBeenCalledWith({
      challengeId: "challenge-1",
      phoneNumber: "+919876543210",
      otp: "123456",
    });
  });

  it("rejects a customer account, revokes its session and keeps tokens cleared", async () => {
    const user = userEvent.setup();
    vi.mocked(authApi.verifyOtp).mockResolvedValue(session("CUSTOMER"));
    vi.mocked(authApi.getCurrentUser).mockResolvedValue(session("CUSTOMER").user);
    vi.mocked(authApi.logout).mockResolvedValue();
    renderLogin();

    await user.type(await requestCode(user), "123456");
    await user.click(screen.getByRole("button", { name: "Verify and sign in" }));

    expect(
      await screen.findByText(/does not have access to the Dharma admin portal/i),
    ).toBeInTheDocument();
    expect(authApi.logout).toHaveBeenCalledWith("session-1");
    expect(getSessionTokens()).toBeNull();
    expect(screen.queryByText(/Signed in as/)).not.toBeInTheDocument();
  });

  it("shows a friendly message for an incorrect code", async () => {
    const user = userEvent.setup();
    const config = { headers: new AxiosHeaders() };
    const response = {
      status: 401,
      data: { code: "otp_invalid" },
      headers: {},
      config,
      statusText: "",
    } as AxiosResponse;
    vi.mocked(authApi.verifyOtp).mockRejectedValue(
      new AxiosError("401", "ERR_BAD_REQUEST", config, {}, response),
    );
    renderLogin();

    await user.type(await requestCode(user), "000000");
    await user.click(screen.getByRole("button", { name: "Verify and sign in" }));

    await waitFor(() =>
      expect(screen.getByRole("alert")).toHaveTextContent("The verification code is incorrect."),
    );
    expect(authApi.getCurrentUser).not.toHaveBeenCalled();
  });

  it("disables resend until the server's cooldown has passed", async () => {
    const user = userEvent.setup();
    renderLogin();
    await requestCode(user);

    expect(screen.getByRole("button", { name: /Resend code in \d+s/ })).toBeDisabled();
  });
});
