import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";

import { asAdmin, asApprover, asPartner, openPortal } from "@/features/food/openPortal";
import { page } from "@/features/food/testData";
import { Refusal, type Routes, serveApi } from "@/test/fakeApi";

import { category, categoryId, listItem, otherCategoryId, poojaId } from "./testData";

const list = "GET /admin/poojas";
const categories = "GET /admin/pooja-categories";
const categoryUrl = `/admin/pooja-categories/${categoryId}`;

describe("list of Poojas", () => {
  async function openList(over: Routes = {}, path = "/poojas") {
    const api = serveApi({ [list]: page([listItem()]), [categories]: [category()], ...over });
    const user = userEvent.setup();
    const { router } = openPortal(path, asAdmin);
    await screen.findByRole("heading", { level: 1, name: "Poojas" });
    return { api, user, router, last: () => api.sent(list).at(-1)!.params };
  }

  it("shows what customers see apart from the state of the latest version", async () => {
    await openList({
      [list]: page([
        listItem(),
        listItem({
          id: "2",
          name: "Other Pooja",
          publication: "published",
          revisionStatus: "pending_approval",
          liveRevisionNumber: 1,
          lastRevisionNumber: 2,
        }),
      ]),
    });
    expect(await screen.findByRole("row", { name: /Test Pooja/ })).toHaveTextContent(
      /Test home rituals.*Never published.*1.*Draft.*2 h 30 min.*2.*₹2,500\.50/,
    );
    expect(screen.getByRole("row", { name: /Other Pooja/ })).toHaveTextContent(
      /Published.*2.*Pending approval/,
    );
    expect(screen.getByRole("link", { name: "Test Pooja" })).toHaveAttribute(
      "href",
      `/poojas/${poojaId}`,
    );
  });

  it("searches and filters on the server, from the first page, and keeps it in the address", async () => {
    const { user, router, last } = await openList(
      { [list]: page([listItem()], 90) },
      "/poojas?page=3",
    );
    await screen.findByRole("row", { name: /Test Pooja/ });
    expect(last()).toEqual({ page: 3, pageSize: 20 });
    await user.type(screen.getByLabelText("Search"), " home {Enter}");
    await waitFor(() => expect(last()).toEqual({ search: "home", page: 1, pageSize: 20 }));
    await user.click(screen.getByRole("combobox", { name: /^Category/ }));
    await user.click(await screen.findByRole("option", { name: "Test home rituals" }));
    await user.click(screen.getByRole("combobox", { name: /^Status/ }));
    await user.click(await screen.findByRole("option", { name: "Pending approval" }));
    await waitFor(() =>
      expect(last()).toEqual({
        search: "home",
        categoryId,
        status: "pending_approval",
        page: 1,
        pageSize: 20,
      }),
    );
    expect(router.state.location.search).toBe(
      `?search=home&category=${categoryId}&status=pending_approval`,
    );
  });

  it("offers a filter for every state", async () => {
    const { user } = await openList();
    await user.click(screen.getByRole("combobox", { name: /^Status/ }));
    expect((await screen.findAllByRole("option")).map((option) => option.textContent)).toEqual([
      "All statuses",
      "Draft",
      "Pending approval",
      "Rejected",
      "Approved, not yet published",
      "Published",
      "Unpublished",
      "Archived",
    ]);
  });

  it("goes back to the last page, and says when nothing is found", async () => {
    const { last } = await openList({ [list]: page([], 0) }, "/poojas?page=9");
    await waitFor(() => expect(last()).toMatchObject({ page: 1 }));
    expect(await screen.findByText("No Poojas found")).toBeVisible();
  });

  it("can be loaded again after a failure", async () => {
    const { api, user } = await openList({ [list]: new Refusal(500) });
    api.routes[list] = page([listItem()]);
    await user.click(await screen.findByRole("button", { name: /try again|retry/i }));
    expect(await screen.findByRole("row", { name: /Test Pooja/ })).toBeVisible();
  });

  it.each(["/poojas", "/poojas/new", `/poojas/${poojaId}`, `/poojas/${poojaId}/edit`])(
    "keeps everybody else away from %s, and asks the server nothing",
    async (path) => {
      const api = serveApi({});
      openPortal(path, asPartner);
      expect(await screen.findByText("Access denied")).toBeVisible();
      expect(api.requests.filter((request) => request.path.includes("pooja"))).toEqual([]);
    },
  );
});

describe("Pooja categories", () => {
  async function openCategories(
    over: Routes = {},
    as: Parameters<typeof openPortal>[1] = asApprover,
  ) {
    const api = serveApi({
      [categories]: [
        category(),
        category({
          id: otherCategoryId,
          name: "Test festivals",
          isActive: false,
          publishedPoojas: 0,
          version: "c2-1",
        }),
      ],
      ...over,
    });
    const user = userEvent.setup();
    openPortal("/pooja-categories", as);
    await screen.findByRole("row", { name: /Test home rituals/ });
    return {
      api,
      user,
      press: async (name: string) => {
        await user.click(screen.getByRole("button", { name }));
        return within(await screen.findByRole("dialog"));
      },
    };
  }

  it("shows an ordinary administrator the categories without any change", async () => {
    await openCategories({}, asAdmin);
    expect(screen.getByText(/only a content approver can change/)).toBeVisible();
    expect(screen.queryByRole("button", { name: /New category|Edit|Activate|Deactivate/ })).toBe(
      null,
    );
  });

  it("offers no deletion", async () => {
    await openCategories();
    expect(screen.queryByRole("button", { name: /delete|remove/i })).toBeNull();
  });

  it("creates one, after checking the form", async () => {
    const { api, user, press } = await openCategories({
      "POST /admin/pooja-categories": category(),
    });
    const dialog = await press("New category");
    await user.click(dialog.getByRole("button", { name: "Create category" }));
    expect(await dialog.findByText("Name is required.")).toBeVisible();
    expect(api.changes()).toEqual([]);
    await user.type(dialog.getByLabelText(/^Name/), " Test vows ");
    await user.clear(dialog.getByLabelText(/^Display order/));
    await user.type(dialog.getByLabelText(/^Display order/), "7");
    await user.click(dialog.getByRole("button", { name: "Create category" }));
    expect(await screen.findByText("The category was created, inactive.")).toBeVisible();
    expect(api.changes()[0]!.body).toEqual({
      name: "Test vows",
      description: null,
      displayOrder: 7,
    });
  });

  it("shows on the name that it is taken", async () => {
    const { user, press } = await openCategories({
      [`PUT ${categoryUrl}`]: new Refusal(409, "pooja_category_name_taken"),
    });
    const dialog = await press("Edit Test home rituals");
    expect(dialog.getByText(/Customers see the change at once/)).toBeVisible();
    await user.click(dialog.getByRole("button", { name: "Save category" }));
    expect(await dialog.findByText("Another category already uses this name.")).toBeVisible();
  });

  it("does not send an outdated change again", async () => {
    const { api, user, press } = await openCategories({
      [`PUT ${categoryUrl}`]: new Refusal(412, "version_mismatch"),
    });
    const dialog = await press("Edit Test home rituals");
    await user.click(dialog.getByRole("button", { name: "Save category" }));
    expect(await dialog.findByText(/Somebody else changed this/)).toBeVisible();
    expect(dialog.getByRole("button", { name: "Save category" })).toBeDisabled();
    expect(api.changes().map(({ ifMatch }) => ifMatch)).toEqual(['"c1-3"']);
  });

  it("says what a deactivation does to its Poojas, and activates another one", async () => {
    const { api, user, press } = await openCategories({
      [`POST ${categoryUrl}/deactivate`]: category({ isActive: false }),
      [`POST /admin/pooja-categories/${otherCategoryId}/activate`]: category(),
    });
    let dialog = await press("Deactivate Test home rituals");
    expect(dialog.getByText(/stop seeing this category and its 2 published Poojas/)).toBeVisible();
    await user.click(dialog.getByRole("button", { name: "Deactivate" }));
    expect(await screen.findByText("The category is inactive.")).toBeVisible();
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    dialog = await press("Activate Test festivals");
    await user.click(dialog.getByRole("button", { name: "Activate" }));
    expect(await screen.findByText("The category is active.")).toBeVisible();
    expect(api.changes().map(({ ifMatch }) => ifMatch)).toEqual(['"c1-3"', '"c2-1"']);
  });
});
