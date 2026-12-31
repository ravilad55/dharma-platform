import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";

import { asAdmin, asApprover, openPortal } from "@/features/food/openPortal";
import { account, page } from "@/features/food/testData";
import { noAnswer, Refusal, type Routes, serveApi } from "@/test/fakeApi";

import {
  approverId,
  category,
  event,
  lamp,
  pooja,
  poojaId,
  released,
  revision,
  writerId,
} from "./testData";
import type { AdminPooja } from "./types";

const url = `/admin/poojas/${poojaId}`;
const pending = pooja({ working: revision({ status: "pending_approval" }) });
const approved = pooja({ working: revision({ status: "approved" }) });
const published = pooja({ publication: "published", live: released(), working: null });
const unpublished = pooja({ publication: "unpublished", live: released(), working: null });

async function openPooja(
  value: AdminPooja,
  over: Routes = {},
  as: Parameters<typeof openPortal>[1] = asApprover,
) {
  const api = serveApi({
    [`GET ${url}`]: value,
    [`GET ${url}/revisions`]: [value.live, value.working].filter(Boolean),
    [`GET ${url}/history`]: [event()],
    "GET /admin/pooja-categories": [category()],
    "GET /admin/users": page([
      account({ id: writerId, displayName: "Wanda Writer" }),
      account({ id: approverId, displayName: "Arun Approver" }),
    ]),
    ...over,
  });
  const user = userEvent.setup();
  openPortal(`/poojas/${poojaId}`, as);
  await screen.findByRole("heading", { level: 1, name: "Test Pooja" });
  return {
    api,
    user,
    press: async (name: string) => {
      await user.click(await screen.findByRole("button", { name }));
      return within(await screen.findByRole("dialog"));
    },
  };
}

const actions = [
  "Submit for approval",
  "Withdraw to draft",
  "Approve",
  "Reject",
  "Publish",
  "Publish again",
  "Unpublish",
  "Start a new version",
  "Archive",
];
const offered = () => [
  ...(screen.queryByRole("link", { name: "Edit" }) ? ["Edit"] : []),
  ...actions.filter((name) => screen.queryByRole("button", { name })),
];

describe("steps offered", () => {
  const rejected = pooja({ working: revision({ status: "rejected" }) });
  const publishedWithDraft = pooja({
    publication: "published",
    live: released(),
    working: revision({ number: 2 }),
  });
  const archived = pooja({ publication: "archived", live: released(), working: null });
  const states: [string, AdminPooja, string[], string[]][] = [
    ["a draft", pooja(), ["Edit", "Submit for approval"], ["Archive"]],
    ["a pending version", pending, ["Withdraw to draft"], ["Approve", "Reject", "Archive"]],
    ["a rejected version", rejected, ["Edit"], ["Archive"]],
    ["an approved version", approved, ["Withdraw to draft"], ["Publish", "Archive"]],
    ["a published Pooja", published, ["Start a new version"], ["Unpublish"]],
    [
      "a published Pooja with a draft",
      publishedWithDraft,
      ["Edit", "Submit for approval"],
      ["Unpublish"],
    ],
    ["an unpublished Pooja", unpublished, ["Start a new version"], ["Publish again", "Archive"]],
    ["an archived Pooja", archived, [], []],
  ];

  it.each(states)("for %s", async (_, value, everyone, approver) => {
    await openPooja(value);
    expect(offered().sort()).toEqual([...everyone, ...approver].sort());
  });

  it.each(states)("without any decision to an ordinary administrator, for %s", async (...state) => {
    const [, value, everyone] = state;
    await openPooja(value, {}, asAdmin);
    expect(offered().sort()).toEqual([...everyone].sort());
  });
});

describe("one Pooja", () => {
  it("previews what customers read, without internal details", async () => {
    await openPooja(pooja());
    const preview = await screen.findByRole("group", { name: "Customer preview of version 1" });
    expect(preview).toHaveTextContent(
      /Test Pooja.*A short text.*₹2,500\.50.*2 h 30 min.*2 Pandits/,
    );
    expect(preview).toHaveTextContent(/Marathi, Sanskrit.*A long text.*Clean the room/);
    expect(preview).toHaveTextContent(/Extra recitation: ₹500.*One more hour/);
    expect(preview).toHaveTextContent(
      /The Pandit brings it.*Lamp – 2 pieces \(required\) · Dharma.*in the shop: Clay diya/,
    );
    expect(preview).toHaveTextContent(/Flowers – 1\.5 kg \(optional\) · Customer.*Fresh ones/);
    expect(preview).not.toHaveTextContent(/Wanda|Test shop|Display order|draft/i);
    expect((await screen.findAllByText("Wanda Writer"))[0]).toBeVisible();
  });

  it("warns about a product that is not on sale and an inactive category", async () => {
    const hidden = { ...lamp, product: { ...lamp.product!, isVisibleToCustomers: false } };
    await openPooja(pooja({ working: revision({ samagri: [hidden] }) }), {
      "GET /admin/pooja-categories": [category({ isActive: false })],
    });
    expect(await screen.findByText(/is inactive\. Customers do not see this Pooja/)).toBeVisible();
    expect(screen.getByText(/Not on sale in the shop now: Clay diya/)).toBeVisible();
    expect(screen.getByRole("group", { name: /Customer preview/ })).not.toHaveTextContent(
      "Clay diya",
    );
  });

  it("shows a new version beside the published one, and what differs", async () => {
    await openPooja(
      pooja({
        publication: "published",
        live: released(),
        working: revision({ number: 2, basePriceMinor: 300000 }),
      }),
    );
    expect(
      screen.getByRole("region", { name: "Version 1, visible to customers" }),
    ).toHaveTextContent("₹2,500.50");
    const next = screen.getByRole("region", { name: "Version 2, not visible to customers" });
    expect(next).toHaveTextContent("₹3,000");
    expect(next).toHaveTextContent("Differs from version 1 in: base price.");
  });

  it("shows why a version was rejected, all versions and every step", async () => {
    const rejected = revision({ status: "rejected" });
    const { user } = await openPooja(pooja({ working: rejected }), {
      [`GET ${url}/history`]: [
        event(),
        event({ step: "submitted" }),
        event({ step: "rejected", note: "Price is missing a zero", byUserId: approverId }),
      ],
    });
    expect(await screen.findByText("Rejected: Price is missing a zero")).toBeVisible();
    const history = within(screen.getByRole("region", { name: "History" }));
    const steps = await history.findAllByRole("listitem");
    expect(steps).toHaveLength(3);
    await waitFor(() =>
      expect(steps[0]).toHaveTextContent(/Rejected.*Arun Approver.*Price is missing a zero/),
    );
    expect(steps[2]).toHaveTextContent(/Created.*Wanda Writer/);
    const versions = within(screen.getByRole("region", { name: "Versions" }));
    await user.click(await versions.findByRole("button", { name: "Show version 1" }));
    expect(versions.getByRole("group", { name: "Customer preview of version 1" })).toBeVisible();
  });

  it("says when it does not exist", async () => {
    serveApi({ [`GET ${url}`]: new Refusal(404, "pooja_not_found") });
    openPortal(`/poojas/${poojaId}`, asAdmin);
    expect(await screen.findByText("Pooja not found")).toBeVisible();
  });
});

describe("taking a step", () => {
  it.each([
    ["Submit for approval", "Submit", pooja(), "/submit", undefined, "The version was submitted."],
    [
      "Withdraw to draft",
      "Withdraw",
      approved,
      "/withdraw",
      undefined,
      "The version is a draft again.",
    ],
    ["Approve", "Approve", pending, "/approve", undefined, "The version was approved."],
    [
      "Publish",
      "Publish",
      approved,
      "/publish",
      { revisionNumber: 1 },
      "The version is published.",
    ],
    [
      "Publish again",
      "Publish again",
      unpublished,
      "/publish",
      { revisionNumber: 1 },
      "The version is published again.",
    ],
    [
      "Start a new version",
      "Start version",
      published,
      "/revisions",
      undefined,
      "A new draft was started.",
    ],
    [
      "Unpublish",
      "Unpublish",
      published,
      "/unpublish",
      { note: null },
      "The Pooja was unpublished.",
    ],
    ["Archive", "Archive", unpublished, "/archive", { note: null }, "The Pooja was archived."],
  ])("%s, only after a confirmation", async (name, confirm, value, path, body, done) => {
    const { api, user, press } = await openPooja(value, { [`POST ${url}${path}`]: value });
    const dialog = await press(name);
    expect(api.changes()).toEqual([]);
    await user.click(dialog.getByRole("button", { name: confirm }));
    expect(await screen.findByText(done)).toBeVisible();
    expect(api.changes()).toEqual([
      expect.objectContaining({ method: "POST", path: `${url}${path}`, ifMatch: '"p1-4"', body }),
    ]);
  });

  it("rejects only with a reason", async () => {
    const { api, user, press } = await openPooja(pending, { [`POST ${url}/reject`]: pending });
    const dialog = await press("Reject");
    await user.click(dialog.getByRole("button", { name: "Reject" }));
    expect(await dialog.findByText("Enter the reason.")).toBeVisible();
    expect(api.changes()).toEqual([]);
    await user.type(dialog.getByLabelText(/Internal reason/), " Too short ");
    await user.click(dialog.getByRole("button", { name: "Reject" }));
    expect(await screen.findByText("The version was rejected.")).toBeVisible();
    expect(api.changes()[0]!.body).toEqual({ note: "Too short" });
  });

  it("cannot approve what somebody changed meanwhile", async () => {
    const { api, user, press } = await openPooja(pending, {
      [`POST ${url}/approve`]: new Refusal(412, "version_mismatch"),
    });
    const dialog = await press("Approve");
    await user.click(dialog.getByRole("button", { name: "Approve" }));
    expect(await dialog.findByText(/Somebody else changed this/)).toBeVisible();
    expect(dialog.getByRole("button", { name: "Approve" })).toBeDisabled();
    expect(api.changes()).toHaveLength(1);
  });

  it.each([
    [new Refusal(409, "pooja_category_inactive"), /The category is inactive/],
    [new Refusal(403), /do not have permission/],
    [new Refusal(503, "pooja_outcome_unknown"), /not known yet whether this change was saved/],
    [noAnswer, /Unable to reach the Dharma server/],
  ])("explains a refused publication", async (refusal, text) => {
    const { user, press } = await openPooja(approved, { [`POST ${url}/publish`]: refusal });
    const dialog = await press("Publish");
    await user.click(dialog.getByRole("button", { name: "Publish" }));
    expect(await dialog.findByText(text)).toBeVisible();
  });
});
