import { act, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";

import { routes as portalRoutes } from "@/app/routes";
import { businessId, outletRow, partnerBusiness } from "@/features/food/testData";
import { ownPandit } from "@/features/pandits/testData";
import { noAnswer, Refusal, type Routes, serveApi } from "@/test/fakeApi";
import { renderRoutes } from "@/test/render";

import { getSessionTokens } from "./session";

const businesses = "GET /partner/food/businesses";
const pandits = "GET /partner/pandits";

function user(roles: string[]) {
  return { id: "user-1", displayName: "Tara Test", scope: "", roles, sessionId: "session-1" };
}

/** The real sign-in page, provider, routes and layout over an API with these answers. */
async function signIn(answers: Routes, roles: string[] = []) {
  const now = Date.now();
  const api = serveApi({
    "POST /auth/request-otp": {
      challengeId: "challenge-1",
      maskedPhone: "+91****01",
      expiresAtUtc: new Date(now + 300_000).toISOString(),
      resendAvailableAtUtc: new Date(now + 30_000).toISOString(),
    },
    "POST /auth/verify-otp": {
      user: user(roles),
      accessToken: "access",
      accessTokenExpiresAtUtc: "",
      refreshToken: "refresh",
      refreshTokenExpiresAtUtc: "",
      sessionId: "session-1",
      tokenType: "Bearer",
    },
    "POST /auth/logout": {},
    [pandits]: [],
    ...answers,
  });
  const actor = userEvent.setup();
  const view = renderRoutes(portalRoutes, "/login");
  await actor.type(screen.getByLabelText(/phone number/i), "+910000000001");
  await actor.click(screen.getByRole("button", { name: "Send verification code" }));
  await actor.type(await screen.findByLabelText(/verification code/i), "123456");
  await actor.click(screen.getByRole("button", { name: "Verify and sign in" }));
  return { api, actor, ...view };
}

const navigation = () => screen.findByRole("navigation", { name: "Main navigation" });

describe("sign-in of Pandits", () => {
  const linked = {
    "GET /auth/me": new Refusal(403),
    [businesses]: [],
    [pandits]: [ownPandit()],
  };

  it("leads a linked account to the own profile, and offers nothing else", async () => {
    const { router, api } = await signIn(linked, ["ADMIN"]);
    expect(await screen.findByRole("heading", { level: 1, name: "My profile" })).toBeVisible();
    expect(router.state.location.pathname).toBe("/partner/pandit");
    expect(await screen.findByRole("heading", { name: "Pandit Asha Joshi" })).toBeVisible();
    expect(await navigation()).toHaveTextContent(/^PanditMy profileWorking times$/);
    expect(api.unexpected).toEqual([]);
  });

  it("does not call a failed check a missing access", async () => {
    const { api } = await signIn({ ...linked, [pandits]: noAnswer });
    expect(await screen.findByText(/unable to reach the dharma server/i)).toBeVisible();
    expect(api.sent("POST /auth/logout")).toHaveLength(0);
    expect(getSessionTokens()).toBeNull();
  });

  it("keeps the food pages of somebody who is both", async () => {
    await signIn({ ...linked, [businesses]: [partnerBusiness()] });
    expect(await screen.findByRole("heading", { level: 1, name: "My business" })).toBeVisible();
    expect(await navigation()).toHaveTextContent("My food business");
    expect(await navigation()).toHaveTextContent("PanditMy profile");
  });
});

describe("sign-in of food partners", () => {
  const partner = {
    "GET /auth/me": new Refusal(403),
    [businesses]: [partnerBusiness()],
    [`GET /partner/food/businesses/${businessId}/outlets`]: [outletRow()],
  };

  it("leads a member without a portal role to the own business, not to a refusal", async () => {
    const { router, api } = await signIn(partner);
    expect(await screen.findByRole("heading", { level: 1, name: "My business" })).toBeVisible();
    expect(router.state.location.pathname).toBe("/partner/food/business");
    expect(await screen.findByRole("heading", { name: "Test Kitchen" })).toBeVisible();
    expect(getSessionTokens()?.accessToken).toBe("access");
    expect(api.unexpected).toEqual([]);
    expect(await navigation()).toHaveTextContent(
      /^My food businessOrdersKitchenMy businessMy outlets$/,
    );
  });

  it("refuses an account without role and membership, and ends its session", async () => {
    const { api } = await signIn({ "GET /auth/me": new Refusal(403), [businesses]: [] });
    expect(await screen.findByText(/does not have access to the Dharma/i)).toBeVisible();
    expect(api.sent("POST /auth/logout")).toHaveLength(1);
    expect(getSessionTokens()).toBeNull();
  });

  it("does not call a failed check of the memberships a missing access", async () => {
    const { api } = await signIn({ "GET /auth/me": new Refusal(403), [businesses]: noAnswer });
    expect(await screen.findByText(/unable to reach the dharma server/i)).toBeVisible();
    expect(screen.queryByText(/does not have access/i)).toBeNull();
    expect(api.sent("POST /auth/logout")).toHaveLength(0);
    expect(getSessionTokens()).toBeNull();
  });

  it("never takes a role from the answer to the code", async () => {
    // The sign-in answer claims ADMIN; the server refuses /auth/me.
    await signIn(partner, ["ADMIN"]);
    expect(await screen.findByRole("heading", { level: 1, name: "My business" })).toBeVisible();
    expect(await navigation()).not.toHaveTextContent("Customers");
  });

  it("keeps the sign-in of administrators, also when the memberships cannot be read", async () => {
    const { router } = await signIn({ "GET /auth/me": user(["ADMIN"]), [businesses]: noAnswer });
    expect(await screen.findByRole("heading", { level: 1, name: "Dashboard" })).toBeVisible();
    expect(router.state.location.pathname).toBe("/");
    expect(await navigation()).not.toHaveTextContent("My food business");
  });

  it("adds the food pages for a Pooja shop owner who is a member too", async () => {
    await signIn({ "GET /auth/me": user(["POOJA_SHOP"]), [businesses]: [partnerBusiness()] });
    expect(await screen.findByRole("heading", { level: 1, name: "Dashboard" })).toBeVisible();
    expect(await navigation()).toHaveTextContent("My shop orders");
    expect(await navigation()).toHaveTextContent("My food business");
    expect(await navigation()).not.toHaveTextContent("Food businesses");
  });

  it("returns to the sign-in page when the session ends, for example for a deactivated account", async () => {
    const { api, actor } = await signIn(partner);
    await screen.findByRole("heading", { name: "Test Kitchen" });
    api.routes[`GET /partner/food/businesses/${businessId}/outlets`] = new Refusal(401);
    api.routes[businesses] = new Refusal(401);
    api.routes["POST /auth/refresh"] = new Refusal(401);
    api.routes["POST /partner/food/businesses"] = new Refusal(401);
    await actor.click(screen.getByRole("button", { name: "Apply for another business" }));
    const type = (label: RegExp, text: string) => actor.type(screen.getByLabelText(label), text);
    await type(/legal name/i, "Second");
    await type(/display name/i, "Second");
    await type(/contact phone/i, "+910000000001");
    await act(() => actor.click(screen.getByRole("button", { name: "Create application" })));
    expect(await screen.findByText(/your session has ended/i)).toBeVisible();
    await waitFor(() => expect(getSessionTokens()).toBeNull());
    expect(screen.queryByText("Test Kitchen")).toBeNull();
  });
});
