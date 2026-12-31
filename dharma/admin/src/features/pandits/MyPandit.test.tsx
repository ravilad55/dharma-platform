import { screen } from "@testing-library/react";

import { PortalRole } from "@/features/auth/roles";
import { asAdmin, asPandit, asPartner, openPortal } from "@/features/food/openPortal";
import { Refusal, serveApi } from "@/test/fakeApi";

import { ownPandit, panditId } from "./testData";
import type { OwnPandit } from "./types";

const own = "GET /partner/pandits";
const refused = () => screen.findByRole("heading", { level: 1, name: "Access denied" });

describe("the own page of a Pandit", () => {
  it.each([
    [{}, /awaits verification/, /Verification by Dharma\s*Activation by a Dharma administrator/],
    [
      { verificationStatus: "verified", missing: ["provider_inactive"] },
      /verified, but it is not active/,
      /Activation by a Dharma administrator/,
    ],
    [
      { verificationStatus: "verified", providerStatus: "active", missing: [] },
      /verified and active/,
      /Nothing/,
    ],
    [
      { verificationStatus: "rejected" },
      /not verified at present.*Contact Dharma support/,
      /Verification by Dharma/,
    ],
    [
      { verificationStatus: "revoked", providerStatus: "active", missing: ["not_verified"] },
      /not verified at present/,
      /Verification by Dharma/,
    ],
  ] as [Partial<OwnPandit>, RegExp, RegExp][])(
    "explains where the profile stands: %j",
    async (over, summary, missing) => {
      const api = serveApi({ [own]: [ownPandit(over)] });
      openPortal("/partner/pandit", asPandit);
      expect(await screen.findByText(summary)).toBeVisible();
      expect(screen.getByRole("region", { name: "Status" })).toHaveTextContent(missing);
      expect(screen.getByRole("region", { name: "Pandit Asha Joshi" })).toHaveTextContent(
        /Homam at home.*12.*Pune.*Maharashtra.*Marathi, Sanskrit/,
      );
      expect(screen.getByText(/Not a government accreditation/)).toBeVisible();
      expect(api.requests.map(({ method, path }) => `${method} ${path}`)).toEqual([own]);
    },
  );

  it("offers nothing to change", async () => {
    serveApi({ [own]: [ownPandit()] });
    openPortal("/partner/pandit", asPandit);
    const main = await screen.findByRole("main");
    await screen.findByText(/awaits verification/);
    expect(main.querySelectorAll("button, input, textarea, select, form")).toHaveLength(0);
  });

  it("shows no old data after the access was revoked", async () => {
    serveApi({ [own]: [] });
    openPortal("/partner/pandit", asPandit);
    expect(await screen.findByText("No profile is linked to your account")).toBeVisible();
  });

  it("offers a new attempt when the profile cannot be loaded", async () => {
    serveApi({ [own]: new Refusal(500) });
    openPortal("/partner/pandit", asPandit);
    expect(await screen.findByRole("button", { name: /try again|retry/i })).toBeVisible();
  });

  it("is where a Pandit without a role starts", async () => {
    serveApi({ [own]: [ownPandit()] });
    const { router } = openPortal("/", asPandit);
    await screen.findByRole("heading", { level: 1, name: "My profile" });
    expect(router.state.location.pathname).toBe("/partner/pandit");
  });
});

describe("separation of Pandits from everybody else", () => {
  it.each([
    "/pandits",
    `/pandits/${panditId}`,
    "/customers",
    "/shops",
    "/orders",
    "/access-control",
    "/my-shop/products",
    "/food/businesses",
    "/partner/food/business",
    "/partner/food/orders",
  ])("refuses a Pandit %s before asking the server", async (path) => {
    const api = serveApi({});
    openPortal(path, asPandit);
    await refused();
    expect(api.requests).toEqual([]);
  });

  it.each([
    ["a food partner", asPartner],
    ["a shop owner", { roles: [PortalRole.PoojaShop] }],
  ])("refuses %s the Pandits of administrators and the own page", async (_, who) => {
    for (const path of ["/pandits", `/pandits/${panditId}`, "/partner/pandit"]) {
      const api = serveApi({});
      const { router } = openPortal(path, who);
      expect(
        (await screen.findAllByRole("heading", { name: "Access denied" })).length,
      ).toBeGreaterThan(0);
      expect(router.state.location.pathname).toBe(path);
      expect(api.requests).toEqual([]);
    }
  });

  it("refuses an administrator without a linked account the page of a Pandit", async () => {
    const api = serveApi({});
    openPortal("/partner/pandit", asAdmin);
    await refused();
    expect(api.requests).toEqual([]);
  });
});
