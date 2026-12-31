import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";

import { asAdmin, openPortal } from "@/features/food/openPortal";
import { account, page } from "@/features/food/testData";
import { noAnswer, Refusal, type Routes, serveApi } from "@/test/fakeApi";

import { adminPandit, listItem, panditId, panditMember, submitted } from "./testData";

const list = "GET /admin/pandits";
const create = "POST /admin/pandits";

async function openList(over: Routes = {}, path = "/pandits") {
  const api = serveApi({ [list]: page([listItem()]), ...over });
  const user = userEvent.setup();
  const { router } = openPortal(path, asAdmin);
  await screen.findByRole("heading", { level: 1, name: "Pandits" });
  return { api, user, router, last: () => api.sent(list).at(-1)!.params };
}

describe("list of Pandits", () => {
  it("shows the three states apart, and leads to the Pandit", async () => {
    await openList({
      [list]: page([
        listItem(),
        listItem({
          id: "2",
          displayName: "Pandit Hari",
          providerStatus: "active",
          verificationStatus: "verified",
          missing: [],
        }),
      ]),
    });
    expect(await screen.findByRole("row", { name: /Asha Joshi/ })).toHaveTextContent(
      /Pune, Maharashtra.*Inactive.*Awaiting verification.*Not active, Not verified, No account that can sign in/,
    );
    expect(screen.getByRole("row", { name: /Pandit Hari/ })).toHaveTextContent(
      /Active.*Verified.*—/,
    );
    expect(screen.getByRole("link", { name: "Pandit Asha Joshi" })).toHaveAttribute(
      "href",
      `/pandits/${panditId}`,
    );
  });

  it("searches and filters on the server, from the first page, and keeps it in the address", async () => {
    const { user, router, last } = await openList(
      { [list]: page([listItem()], 90) },
      "/pandits?page=3",
    );
    await screen.findByRole("row", { name: /Asha Joshi/ });
    expect(last()).toEqual({ page: 3, pageSize: 20 });

    await user.type(screen.getByLabelText("Search"), " Pune {Enter}");
    await waitFor(() => expect(last()).toEqual({ search: "Pune", page: 1, pageSize: 20 }));
    await user.click(screen.getByRole("combobox", { name: /^Status/ }));
    await user.click(await screen.findByRole("option", { name: "Active" }));
    await user.click(screen.getByRole("combobox", { name: /^Verification/ }));
    await user.click(await screen.findByRole("option", { name: "Verified" }));
    await waitFor(() =>
      expect(last()).toEqual({
        search: "Pune",
        providerStatus: "active",
        verificationStatus: "verified",
        page: 1,
        pageSize: 20,
      }),
    );
    expect(router.state.location.search).toBe("?search=Pune&status=active&verification=verified");
    await user.click(screen.getByRole("button", { name: /next page/i }));
    await waitFor(() => expect(last()).toMatchObject({ search: "Pune", page: 2 }));
  });

  it("goes back to the last page when the address names a later one", async () => {
    const { last } = await openList(
      {
        [list]: ({ params }: { params: Record<string, unknown> }) =>
          page(params["page"] === 2 ? [listItem()] : [], 21),
      },
      "/pandits?page=9",
    );
    expect(await screen.findByRole("row", { name: /Asha Joshi/ })).toBeVisible();
    expect(last()).toMatchObject({ page: 2 });
  });

  it("says when nothing is found or the list cannot be loaded, and loads it again", async () => {
    const { api, user } = await openList({ [list]: new Refusal(500) });
    await user.click(await screen.findByRole("button", { name: /try again|retry/i }));
    api.routes[list] = page([]);
    await user.click(await screen.findByRole("button", { name: /try again|retry/i }));
    expect(await screen.findByText("No Pandits found")).toBeVisible();
  });
});

describe("creating a Pandit", () => {
  async function fill(user: ReturnType<typeof userEvent.setup>) {
    await user.click(screen.getByRole("button", { name: "New Pandit" }));
    const dialog = within(await screen.findByRole("dialog"));
    for (const [label, text] of [
      ["Legal name", "Asha Ramesh Joshi"],
      ["Display name", "Pandit Asha Joshi"],
      ["Years of experience", "12"],
      ["City", "Pune"],
      ["State", "Maharashtra"],
      ["Languages", "Marathi, Sanskrit"],
    ] as const) {
      await user.type(dialog.getByLabelText(new RegExp(`^${label}`)), text);
    }
    return {
      dialog,
      submit: () => user.click(dialog.getByRole("button", { name: "Create Pandit" })),
    };
  }
  const detail: Routes = {
    [`GET /admin/pandits/${panditId}`]: adminPandit(),
    [`GET /admin/pandits/${panditId}/members`]: [panditMember()],
    [`GET /admin/pandits/${panditId}/verifications`]: [submitted],
    "GET /admin/users": page([account()]),
  };

  it("checks the form before it asks the server", async () => {
    const { api, user } = await openList();
    await user.click(screen.getByRole("button", { name: "New Pandit" }));
    await user.click(await screen.findByRole("button", { name: "Create Pandit" }));
    for (const text of [
      "Legal name is required.",
      "Display name is required.",
      "Enter whole years from 0 to 80.",
      "City is required.",
      "State is required.",
      "Enter at least one language.",
    ]) {
      expect(await screen.findByText(text)).toBeVisible();
    }
    expect(api.changes()).toEqual([]);
  });

  it("sends the same key again after a lost answer, and opens the one Pandit", async () => {
    const { api, user, router } = await openList({ [create]: noAnswer, ...detail });
    const { dialog, submit } = await fill(user);
    await submit();
    expect(await dialog.findByText(/No second Pandit is created/)).toBeVisible();
    api.routes[create] = adminPandit();
    await submit();
    await screen.findByRole("heading", { level: 1, name: "Pandit Asha Joshi" });
    expect(router.state.location.pathname).toBe(`/pandits/${panditId}`);
    const [first, second] = api.sent(create);
    expect(first!.idempotencyKey).toMatch(/^[0-9a-f-]{36}$/);
    expect(second!.idempotencyKey).toBe(first!.idempotencyKey);
    expect(second!.body).toEqual({
      legalName: "Asha Ramesh Joshi",
      displayName: "Pandit Asha Joshi",
      description: null,
      experienceYears: 12,
      city: "Pune",
      state: "Maharashtra",
      languages: ["Marathi", "Sanskrit"],
    });
  });

  it("uses another key for another Pandit", async () => {
    const { api, user } = await openList({ [create]: new Refusal(409, "pandit_busy") });
    const first = await fill(user);
    await first.submit();
    expect(await first.dialog.findByText(/being changed by someone else/)).toBeVisible();
    await user.click(first.dialog.getByRole("button", { name: "Cancel" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    await (await fill(user)).submit();
    await waitFor(() => expect(api.sent(create)).toHaveLength(2));
    const [one, two] = api.sent(create);
    expect(one!.idempotencyKey).not.toBe(two!.idempotencyKey);
  });

  it("explains that the first attempt counted when the details were changed after it", async () => {
    const { user } = await openList({ [create]: new Refusal(409, "idempotency_conflict") });
    const { dialog, submit } = await fill(user);
    await submit();
    expect(await dialog.findByText(/created by your first attempt/)).toBeVisible();
    expect(dialog.getByRole("button", { name: "Create Pandit" })).toBeDisabled();
  });

  it("shows a refusal of the server at its field", async () => {
    const { user } = await openList({
      [create]: new Refusal(400, "private_data_not_allowed", {
        errors: { description: ["Do not enter phone numbers."] },
      }),
    });
    const { dialog, submit } = await fill(user);
    await submit();
    expect(await dialog.findByText("Do not enter phone numbers.")).toBeVisible();
    expect(dialog.getByLabelText(/^Description/)).toBeInvalid();
  });
});
