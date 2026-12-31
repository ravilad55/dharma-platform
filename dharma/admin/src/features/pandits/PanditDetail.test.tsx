import { type BoundFunctions, type queries, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";

import { asAdmin, openPortal } from "@/features/food/openPortal";
import { account, page } from "@/features/food/testData";
import { Refusal, type Routes, serveApi } from "@/test/fakeApi";

import {
  activePandit,
  adminPandit,
  adminUserId,
  linkedUserId,
  otherUserId,
  panditId,
  panditMember,
  submitted,
  verifiedPandit,
} from "./testData";
import type { AdminPandit, PanditMember } from "./types";

const url = `/admin/pandits/${panditId}`;

async function openPandit(
  pandit: AdminPandit = adminPandit(),
  members: PanditMember[] = [panditMember()],
  over: Routes = {},
) {
  const api = serveApi({
    [`GET ${url}`]: pandit,
    [`GET ${url}/members`]: members,
    [`GET ${url}/verifications`]: [submitted],
    "GET /admin/users": page([
      account({ id: linkedUserId, displayName: "Asha Account" }),
      account({ id: otherUserId, displayName: "New Account", maskedPhone: "+91******0002" }),
      account({ id: adminUserId, displayName: "Vera Verifier", maskedPhone: "+91******0003" }),
    ]),
    ...over,
  });
  const user = userEvent.setup();
  openPortal(`/pandits/${panditId}`, asAdmin);
  await screen.findByRole("heading", { level: 1, name: "Pandit Asha Joshi" });
  await waitFor(() => expect(screen.queryByText("Loading the history")).toBeNull());
  const dialog = async () => within(await screen.findByRole("dialog"));
  return {
    api,
    user,
    dialog,
    press: async (name: string) => {
      await user.click(await screen.findByRole("button", { name }));
      return dialog();
    },
    act: async (name: string, action: string) => {
      await user.click(await screen.findByRole("button", { name: `Actions for ${name}` }));
      await user.click(await screen.findByRole("menuitem", { name: action }));
      return dialog();
    },
  };
}

const pass = async (
  user: ReturnType<typeof userEvent.setup>,
  dialog: BoundFunctions<typeof queries>,
  names: string[],
  outcome = "Passed",
) => {
  for (const name of names) {
    const group = within(dialog.getByRole("radiogroup", { name }));
    await user.click(group.getByRole("radio", { name: outcome }));
  }
};
const allChecks = [
  "Identity seen",
  "Phone number confirmed",
  "Conversation held",
  "Reference contacted",
];

describe("one Pandit", () => {
  it("shows profile, states, account and history, and claims no accreditation", async () => {
    await openPandit(verifiedPandit(), undefined, {
      [`GET ${url}/verifications`]: [
        submitted,
        {
          ...submitted,
          number: 2,
          fromStatus: "pending",
          toStatus: "rejected",
          reason: "phone_not_confirmed",
          note: "Call again",
          checks: [{ check: "phone_confirmed", passed: false }],
        },
      ],
    });
    expect(screen.getByText("Asha Ramesh Joshi")).toBeVisible();
    expect(screen.getByText("Marathi, Sanskrit")).toBeVisible();
    expect(screen.getByText("Still missing: Not active.")).toBeVisible();
    expect(
      screen.getByText(/Not a government accreditation or a legal certification/),
    ).toBeVisible();
    const steps = within(screen.getByRole("region", { name: "Verification history" })).getAllByRole(
      "listitem",
    );
    expect(steps[0]).toHaveTextContent(
      /Rejected.*Vera Verifier.*Phone number not confirmed.*Phone number confirmed: not passed.*Call again/,
    );
    expect(steps[1]).toHaveTextContent("Submitted");
    expect(await screen.findByRole("row", { name: /Asha Account/ })).toHaveTextContent(
      /Active.*Can sign in/,
    );
  });

  it("says when it does not exist", async () => {
    serveApi({ [`GET ${url}`]: new Refusal(404, "pandit_not_found") });
    openPortal(`/pandits/${panditId}`, asAdmin);
    expect(await screen.findByText("Pandit not found")).toBeVisible();
  });

  it("saves an edited profile with its version, and warns that the verification stays", async () => {
    const { api, user, press } = await openPandit(verifiedPandit(), undefined, {
      [`PUT ${url}/profile`]: verifiedPandit(),
    });
    const dialog = await press("Edit profile");
    expect(dialog.getByText(/saving keeps the verification/)).toBeVisible();
    await user.clear(dialog.getByLabelText(/^City/));
    await user.type(dialog.getByLabelText(/^City/), "Nashik");
    await user.click(dialog.getByRole("button", { name: "Save profile" }));
    expect(await screen.findByText("The profile was saved.")).toBeVisible();
    expect(api.changes()).toEqual([
      expect.objectContaining({
        method: "PUT",
        ifMatch: '"d1-3"',
        body: expect.objectContaining({
          city: "Nashik",
          legalName: "Asha Ramesh Joshi",
        }) as unknown,
      }),
    ]);
  });

  it("does not send again after somebody else changed it, and shows the latest", async () => {
    const { api, user, press } = await openPandit(undefined, undefined, {
      [`PUT ${url}/profile`]: new Refusal(412, "version_mismatch"),
    });
    const dialog = await press("Edit profile");
    api.routes[`GET ${url}`] = adminPandit({ legalName: "Changed Elsewhere", version: "d1-4" });
    await user.click(dialog.getByRole("button", { name: "Save profile" }));
    expect(await dialog.findByText(/Somebody else changed this/)).toBeVisible();
    expect(dialog.getByRole("button", { name: "Save profile" })).toBeDisabled();
    await user.click(dialog.getByRole("button", { name: "Show the latest" }));
    expect(await screen.findByText("Changed Elsewhere")).toBeVisible();
    expect(api.changes()).toHaveLength(1);
  });
});

describe("verification", () => {
  it("needs all four checks and names the open ones", async () => {
    const { api, user, press } = await openPandit(undefined, undefined, {
      [`POST ${url}/verification/verify`]: verifiedPandit(),
    });
    const dialog = await press("Verify");
    const verify = dialog.getByRole("button", { name: "Verify" });
    expect(dialog.getByRole("status")).toHaveTextContent(allChecks.join(", "));
    expect(
      dialog.getAllByRole("radio").filter((radio) => (radio as HTMLInputElement).checked),
    ).toEqual([]);
    await pass(user, dialog, allChecks.slice(0, 3));
    await pass(user, dialog, allChecks.slice(3), "Not passed");
    expect(dialog.getByRole("status")).toHaveTextContent("Still open: Reference contacted.");
    expect(verify).toBeDisabled();
    await pass(user, dialog, allChecks.slice(3));
    await user.type(dialog.getByLabelText("Internal note"), "Met in Pune");
    await user.click(verify);
    expect(await screen.findByText("The Pandit was verified.")).toBeVisible();
    expect(api.changes()[0]).toMatchObject({
      ifMatch: '"d1-3"',
      body: {
        checks: [
          { check: "identity_seen", passed: true },
          { check: "phone_confirmed", passed: true },
          { check: "conversation_held", passed: true },
          { check: "reference_contacted", passed: true },
        ],
        note: "Met in Pune",
      },
    });
  });

  it("rejects with a reason and the recorded checks; Other needs a note", async () => {
    const { api, user, press } = await openPandit(undefined, undefined, {
      [`POST ${url}/verification/reject`]: adminPandit(),
    });
    const dialog = await press("Reject");
    const reject = dialog.getByRole("button", { name: "Reject" });
    await user.click(reject);
    expect(await dialog.findByText("Choose a reason.")).toBeVisible();
    await pass(user, dialog, ["Identity seen"], "Not passed");
    await user.click(dialog.getByRole("combobox", { name: /Reason/ }));
    expect((await screen.findAllByRole("option")).map((option) => option.textContent)).toEqual([
      "Identity not confirmed",
      "Phone number not confirmed",
      "Conversation not satisfactory",
      "Reference not confirmed",
      "Other",
    ]);
    await user.click(screen.getByRole("option", { name: "Other" }));
    await user.click(reject);
    expect(await dialog.findByText('The reason "Other" needs a note.')).toBeVisible();
    expect(api.changes()).toEqual([]);
    await user.type(dialog.getByLabelText(/Internal note/), "Did not come");
    await user.click(reject);
    expect(await screen.findByText("The verification was rejected.")).toBeVisible();
    expect(api.changes()[0]!.body).toEqual({
      reason: "other",
      note: "Did not come",
      checks: [{ check: "identity_seen", passed: false }],
    });
  });

  it("revokes, and reopens after that", async () => {
    const revoked = adminPandit({
      verification: { status: "revoked", verifiedAtUtc: null, verifiedByUserId: null },
      version: "d1-9",
    });
    const { api, user, press } = await openPandit(verifiedPandit(), undefined, {
      [`POST ${url}/verification/revoke`]: () => {
        api.routes[`GET ${url}`] = revoked;
        return revoked;
      },
      [`POST ${url}/verification/reopen`]: adminPandit(),
    });
    let dialog = await press("Revoke verification");
    await user.click(dialog.getByRole("combobox", { name: /Reason/ }));
    await user.click(await screen.findByRole("option", { name: "Quality concern" }));
    await user.click(dialog.getByRole("button", { name: "Revoke verification" }));
    dialog = await press("Reopen");
    await user.click(dialog.getByRole("button", { name: "Reopen" }));
    expect(await screen.findByText("The verification was reopened.")).toBeVisible();
    expect(api.changes().map(({ path, ifMatch, body }) => [path, ifMatch, body])).toEqual([
      [`${url}/verification/revoke`, '"d1-3"', { reason: "quality_concern", note: null }],
      [`${url}/verification/reopen`, '"d1-9"', undefined],
    ]);
  });

  it("offers no decision to an administrator who is or was linked", async () => {
    await openPandit(undefined, [
      panditMember(),
      panditMember({ id: "member-0", userId: "user-1", status: "revoked" }),
    ]);
    expect(await screen.findByText(/another administrator decides/)).toBeVisible();
    expect(screen.queryByRole("button", { name: "Verify" })).toBeNull();
    expect(screen.queryByRole("button", { name: "Reject" })).toBeNull();
  });

  it("does not verify without an account", async () => {
    await openPandit(
      adminPandit({ missing: ["provider_inactive", "not_verified", "no_active_member"] }),
      [],
    );
    expect(screen.getByRole("button", { name: "Verify" })).toBeDisabled();
    expect(screen.getByRole("button", { name: "Activate" })).toBeDisabled();
    expect(await screen.findByText("No account linked")).toBeVisible();
  });
});

describe("status", () => {
  it("activates with the version of the provider", async () => {
    const { api, user, press } = await openPandit(verifiedPandit(), undefined, {
      [`POST ${url}/activate`]: activePandit(),
    });
    const dialog = await press("Activate");
    await user.click(dialog.getByRole("button", { name: "Activate" }));
    expect(await screen.findByText("The Pandit is active.")).toBeVisible();
    expect(api.changes()[0]).toMatchObject({ path: `${url}/activate`, ifMatch: '"v1-4"' });
  });

  it("deactivates only with a reason, and shows a refusal in the dialog", async () => {
    const { api, user, press } = await openPandit(activePandit(), undefined, {
      [`POST ${url}/deactivate`]: new Refusal(409, "provider_status_conflict"),
    });
    const dialog = await press("Deactivate");
    await user.click(dialog.getByRole("combobox", { name: /Reason/ }));
    await user.click(await screen.findByRole("option", { name: "Requested by the Pandit" }));
    await user.click(dialog.getByRole("button", { name: "Deactivate" }));
    expect(await dialog.findByText(/has this status already/)).toBeVisible();
    expect(api.changes()[0]).toMatchObject({
      ifMatch: '"v1-5"',
      body: { reason: "requested_by_pandit", note: null },
    });
  });
});

describe("account", () => {
  it("links an account to a Pandit without one", async () => {
    const { api, user, press } = await openPandit(undefined, [], {
      [`POST ${url}/members`]: panditMember(),
    });
    const dialog = await press("Link account");
    await user.click(dialog.getByRole("button", { name: "Link account" }));
    expect(await dialog.findByText("Choose an account.")).toBeVisible();
    await user.click(dialog.getByRole("combobox", { name: /Account/ }));
    await user.click(await screen.findByRole("option", { name: /Asha Account/ }));
    await user.click(dialog.getByRole("button", { name: "Link account" }));
    expect(await screen.findByText("The account was linked.")).toBeVisible();
    expect(api.changes()[0]!.body).toEqual({ userId: linkedUserId });
  });

  it("replaces it only after choosing and confirming, and explains both effects", async () => {
    const { api, user, act } = await openPandit(activePandit(), undefined, {
      [`POST ${url}/members/member-1/replace`]: {
        previous: panditMember({ status: "revoked" }),
        current: panditMember({ id: "member-2", userId: otherUserId }),
      },
    });
    const dialog = await act("Asha Account", "Replace account");
    expect(dialog.getByText("Asha Account")).toBeVisible();
    expect(dialog.getByText(/current account is revoked/)).toBeVisible();
    expect(
      dialog.getByText(/The verification does not change: it stays “\s*Verified”/),
    ).toBeVisible();
    const replace = dialog.getByRole("button", { name: "Replace account" });
    const confirm = dialog.getByRole("checkbox", { name: /same Pandit/ });
    expect(replace).toBeDisabled();
    expect(confirm).toBeDisabled();
    await user.click(dialog.getByRole("combobox", { name: /New account/ }));
    expect(await screen.findByRole("option", { name: /Asha Account/ })).toHaveAttribute(
      "aria-disabled",
      "true",
    );
    await user.click(screen.getByRole("option", { name: /New Account/ }));
    expect(replace).toBeDisabled();
    await user.click(confirm);
    await user.click(replace);
    expect(await screen.findByText("The account was replaced.")).toBeVisible();
    expect(api.changes()).toEqual([
      expect.objectContaining({
        path: `${url}/members/member-1/replace`,
        ifMatch: '"m1-2"',
        body: { userId: otherUserId },
      }),
    ]);
  });

  it.each([
    ["account_has_pandit", 409, /linked to another Pandit/],
    ["account_is_verifier", 409, /administrator who verified/],
    ["replacement_own_account", 403, /your own account/],
    ["version_mismatch", 412, /Somebody else changed this/],
  ])("explains the refusal %s of a replacement", async (code, status, text) => {
    const { user, act } = await openPandit(verifiedPandit(), undefined, {
      [`POST ${url}/members/member-1/replace`]: new Refusal(status, code),
    });
    const dialog = await act("Asha Account", "Replace account");
    await user.click(dialog.getByRole("combobox", { name: /New account/ }));
    await user.click(await screen.findByRole("option", { name: /New Account/ }));
    await user.click(dialog.getByRole("checkbox"));
    await user.click(dialog.getByRole("button", { name: "Replace account" }));
    expect(await dialog.findByText(text)).toBeVisible();
  });

  it("forgets the refusal of an account when another one is chosen", async () => {
    const { user, act } = await openPandit(verifiedPandit(), undefined, {
      [`POST ${url}/members/member-1/replace`]: new Refusal(409, "account_is_verifier"),
    });
    const dialog = await act("Asha Account", "Replace account");
    const picker = dialog.getByRole("combobox", { name: /New account/ });
    await user.click(picker);
    await user.click(await screen.findByRole("option", { name: /New Account/ }));
    await user.click(dialog.getByRole("checkbox"));
    await user.click(dialog.getByRole("button", { name: "Replace account" }));
    expect(await dialog.findByText(/administrator who verified/)).toBeVisible();
    await user.clear(picker);
    expect(dialog.queryByText(/administrator who verified/)).toBeNull();
    expect(dialog.getByRole("checkbox")).not.toBeChecked();
  });

  it("keeps the block after somebody else's change, whichever account is chosen", async () => {
    const { user, act } = await openPandit(verifiedPandit(), undefined, {
      [`POST ${url}/members/member-1/replace`]: new Refusal(412, "version_mismatch"),
    });
    const dialog = await act("Asha Account", "Replace account");
    const picker = dialog.getByRole("combobox", { name: /New account/ });
    await user.click(picker);
    await user.click(await screen.findByRole("option", { name: /New Account/ }));
    await user.click(dialog.getByRole("checkbox"));
    await user.click(dialog.getByRole("button", { name: "Replace account" }));
    expect(await dialog.findByText(/Somebody else changed this/)).toBeVisible();
    await user.clear(picker);
    await user.click(picker);
    await user.click(await screen.findByRole("option", { name: /New Account/ }));
    await user.click(dialog.getByRole("checkbox"));
    expect(dialog.getByText(/Somebody else changed this/)).toBeVisible();
    expect(dialog.getByRole("button", { name: "Replace account" })).toBeDisabled();
  });

  it("keeps saying that the outcome is unknown when another account is chosen", async () => {
    const { user, act } = await openPandit(verifiedPandit(), undefined, {
      [`POST ${url}/members/member-1/replace`]: new Refusal(503, "pandit_outcome_unknown"),
    });
    const dialog = await act("Asha Account", "Replace account");
    const picker = dialog.getByRole("combobox", { name: /New account/ });
    await user.click(picker);
    await user.click(await screen.findByRole("option", { name: /New Account/ }));
    await user.click(dialog.getByRole("checkbox"));
    await user.click(dialog.getByRole("button", { name: "Replace account" }));
    expect(await dialog.findByText(/not known yet whether this change was saved/)).toBeVisible();
    await user.clear(picker);
    expect(dialog.getByText(/not known yet whether this change was saved/)).toBeVisible();
  });

  it("forgets the refusal in the link dialog too", async () => {
    const { user, press } = await openPandit(undefined, [], {
      [`POST ${url}/members`]: new Refusal(409, "account_has_pandit"),
    });
    const dialog = await press("Link account");
    const picker = dialog.getByRole("combobox", { name: /Account/ });
    await user.click(picker);
    await user.click(await screen.findByRole("option", { name: /Asha Account/ }));
    await user.click(dialog.getByRole("button", { name: "Link account" }));
    expect(await dialog.findByText(/linked to another Pandit/)).toBeVisible();
    await user.clear(picker);
    expect(dialog.queryByText(/linked to another Pandit/)).toBeNull();
  });

  it("revokes and restores while the Pandit is inactive and not verified", async () => {
    const revoked = panditMember({ status: "revoked", version: "m1-3" });
    const { api, user, act } = await openPandit(undefined, undefined, {
      [`POST ${url}/members/member-1/revoke`]: () => {
        api.routes[`GET ${url}/members`] = [revoked];
        return revoked;
      },
      [`POST ${url}/members/member-1/restore`]: panditMember(),
    });
    let dialog = await act("Asha Account", "Revoke access");
    await user.click(dialog.getByRole("button", { name: "Revoke access" }));
    expect(await screen.findByText("The access was revoked.")).toBeVisible();
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    dialog = await act("Asha Account", "Restore");
    await user.click(dialog.getByRole("button", { name: "Restore" }));
    expect(await screen.findByText("The access was restored.")).toBeVisible();
    expect(api.changes().map(({ ifMatch }) => ifMatch)).toEqual(['"m1-2"', '"m1-3"']);
  });

  it("offers only what the server allows", async () => {
    const active = await openPandit(activePandit());
    await active.user.click(
      await screen.findByRole("button", { name: "Actions for Asha Account" }),
    );
    expect((await screen.findAllByRole("menuitem")).map((item) => item.textContent)).toEqual([
      "Replace account",
    ]);
  });

  it("explains a verified Pandit without an account", async () => {
    await openPandit(verifiedPandit({ missing: ["provider_inactive", "no_active_member"] }), [
      panditMember({ status: "revoked" }),
    ]);
    expect(await screen.findByText(/This verified Pandit has no account/)).toBeVisible();
    expect(screen.queryByRole("button", { name: "Link account" })).toBeNull();
    expect(screen.queryByRole("button", { name: /Actions for/ })).toBeNull();
  });
});
