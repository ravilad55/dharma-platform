import { fireEvent, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";

import { createQueryClient } from "@/app/queryClient";
import { product } from "@/features/catalog/testData";
import { asAdmin, openPortal } from "@/features/food/openPortal";
import { page } from "@/features/food/testData";
import { noAnswer, Refusal, type Routes, serveApi } from "@/test/fakeApi";

import { category, categoryId, pooja, poojaId, productId, released, revision } from "./testData";
import { toContentInput, toForm } from "./rules";
import type { AdminPooja, PoojaContentInput } from "./types";

const url = `/admin/poojas/${poojaId}`;
const products = "GET /admin/products";
const common: Routes = {
  "GET /admin/pooja-categories": [category()],
  "GET /admin/users": page([]),
  [products]: page([
    product({ id: productId, name: "Clay diya", shopName: "Test shop" }),
    product({ id: "p-2", name: "Brass bell", shopName: "Test shop", isCustomerVisible: false }),
  ]),
  [`GET ${url}`]: pooja(),
  [`GET ${url}/revisions`]: [revision()],
  [`GET ${url}/history`]: [],
};

/** Long texts are set at once: typing every letter would only make the test slow. */
const enter = (label: RegExp, value: string, within_ = within(document.body)) =>
  fireEvent.change(within_.getByLabelText(label), { target: { value } });

async function choose(user: ReturnType<typeof userEvent.setup>, name: RegExp, option: string) {
  await user.click(await screen.findByRole("combobox", { name }));
  await user.click(await screen.findByRole("option", { name: option }));
}

async function openNew(over: Routes = {}) {
  const api = serveApi({ ...common, ...over });
  const user = userEvent.setup();
  const { router } = openPortal("/poojas/new", asAdmin);
  await screen.findByRole("heading", { level: 1, name: "New Pooja" });
  return {
    api,
    user,
    router,
    save: () => user.click(screen.getByRole("button", { name: "Save draft" })),
  };
}

async function openEdit(value: AdminPooja = pooja(), over: Routes = {}) {
  const api = serveApi({ ...common, [`GET ${url}`]: value, ...over });
  const user = userEvent.setup();
  const { router } = openPortal(`/poojas/${poojaId}/edit`, asAdmin);
  await screen.findByRole("navigation", { name: "Breadcrumb" });
  return {
    api,
    user,
    router,
    save: () => user.click(screen.getByRole("button", { name: "Save draft" })),
  };
}

async function fillBasics(user: ReturnType<typeof userEvent.setup>) {
  await choose(user, /^Category/, "Test home rituals");
  enter(/^Name/, "Test Pooja");
  enter(/^Short description/, "Short");
  enter(/^Description/, "Long");
  enter(/^Duration/, "90");
  enter(/^Number of Pandits/, "3");
  enter(/^Base price/, "1,250.50");
  await choose(user, /^Arrangement/, "The customer arranges everything");
}

describe("writing a new Pooja", () => {
  it("checks the form before it asks the server, and chooses nothing beforehand", async () => {
    const { api, save } = await openNew();
    await screen.findByRole("combobox", { name: /^Category/ });
    await save();
    for (const text of [
      "Choose a category.",
      "Name is required.",
      "Short description is required.",
      "Description is required.",
      "Enter minutes from 15 to 1440.",
      "Choose one.",
      "Please check the highlighted fields.",
    ]) {
      expect(await screen.findByText(text)).toBeVisible();
    }
    expect(api.changes()).toEqual([]);
  });

  it("saves price, charges, Pandits and the checklist as entered, and opens the draft", async () => {
    const { api, user, router, save } = await openNew({ "POST /admin/poojas": pooja() });
    await fillBasics(user);
    await user.click(screen.getByRole("button", { name: "Add an optional charge" }));
    const charge = within(screen.getByRole("group", { name: "Charge 1" }));
    enter(/^Name/, "Extra", charge);
    enter(/^Amount/, "99.99", charge);
    enter(/^Description/, "More", charge);
    await user.click(screen.getByRole("button", { name: "Add an item" }));
    const item = within(screen.getByRole("group", { name: "Item 1" }));
    enter(/^Name/, "Lamp", item);
    enter(/^Quantity/, "0.5", item);
    enter(/^Unit/, "dozen", item);
    await user.click(item.getByRole("combobox", { name: /Supplied by/ }));
    await user.click(await screen.findByRole("option", { name: /Dharma/ }));
    await user.click(item.getByRole("combobox", { name: /Product in the shop/ }));
    expect(await screen.findByRole("option", { name: /Brass bell/ })).toHaveTextContent(
      "customers do not see it now",
    );
    await user.click(screen.getByRole("option", { name: /Clay diya/ }));
    await user.click(item.getByRole("switch", { name: "Required for the Pooja" }));
    await save();
    await waitFor(() => expect(router.state.location.pathname).toBe(`/poojas/${poojaId}`));
    expect(api.changes()).toHaveLength(1);
    expect(api.changes()[0]!.body).toEqual({
      categoryId,
      name: "Test Pooja",
      shortDescription: "Short",
      description: "Long",
      instructions: null,
      locationNotes: null,
      durationMinutes: 90,
      requiredPandits: 3,
      languages: [],
      basePriceMinor: 125050,
      displayOrder: 0,
      charges: [{ name: "Extra", description: "More", amountMinor: 9999 }],
      samagriArrangement: "customer",
      samagri: [
        {
          name: "Lamp",
          description: null,
          quantity: 0.5,
          unit: "dozen",
          isMandatory: false,
          suppliedBy: "dharma",
          productId,
        },
      ],
    });
    expect(api.sent(products)[0]!.params).toMatchObject({ status: "active" });
  });

  it.each([noAnswer, new Refusal(503, "pooja_outcome_unknown")])(
    "does not create a second one after a lost answer",
    async (answer) => {
      const { api, user, save } = await openNew({ "POST /admin/poojas": answer });
      await fillBasics(user);
      await save();
      expect(await screen.findByText(/may have been created already/)).toBeVisible();
      expect(screen.getByRole("button", { name: "Save draft" })).toBeDisabled();
      expect(screen.getByRole("link", { name: "Show the latest" })).toHaveAttribute(
        "href",
        "/poojas",
      );
      expect(api.changes()).toHaveLength(1);
    },
  );

  it("says when there is no category yet", async () => {
    await openNew({ "GET /admin/pooja-categories": [] });
    expect(await screen.findByText(/There is no category yet/)).toBeVisible();
  });
});

describe("editing a draft", () => {
  const body = (api: { changes: () => { body: unknown }[] }) =>
    api.changes()[0]!.body as PoojaContentInput;

  it("starts with everything that is stored, and sends it back with its version", async () => {
    const { api, save } = await openEdit(undefined, { [`PUT ${url}/draft`]: pooja() });
    expect(await screen.findByRole("heading", { level: 1, name: "Edit version 1" })).toBeVisible();
    await screen.findByRole("combobox", { name: /^Category/ });
    await save();
    await waitFor(() => expect(api.changes()).toHaveLength(1));
    expect(api.changes()[0]!.ifMatch).toBe('"p1-4"');
    expect(body(api)).toEqual(toContentInput(toForm(revision()) as never));
  });

  it("reorders and removes items; the order is the one for customers", async () => {
    const { api, user, save } = await openEdit(undefined, { [`PUT ${url}/draft`]: pooja() });
    await user.click(await screen.findByRole("button", { name: "Move Item 2 up" }));
    await user.click(screen.getByRole("button", { name: "Remove Charge 1" }));
    await save();
    await waitFor(() => expect(api.changes()).toHaveLength(1));
    expect(body(api).samagri.map(({ name }) => name)).toEqual(["Flowers", "Lamp"]);
    expect(body(api).samagri[1]!.productId).toBe(productId);
    expect(body(api).charges).toEqual([]);
  });

  it("shows a message of the server on the item it is about", async () => {
    const { save } = await openEdit(undefined, {
      [`PUT ${url}/draft`]: new Refusal(400, "pooja_request_invalid", {
        errors: { "samagri[1].productId": ["This product does not exist."] },
      }),
    });
    await screen.findByRole("group", { name: "Item 2" });
    await save();
    const second = within(screen.getByRole("group", { name: "Item 2" }));
    expect(await second.findByText("This product does not exist.")).toBeVisible();
    expect(screen.getByRole("button", { name: "Save draft" })).toBeEnabled();
  });

  it("does not overwrite what somebody else saved, and keeps the text on the screen", async () => {
    const { api, save } = await openEdit(undefined, {
      [`PUT ${url}/draft`]: new Refusal(412, "version_mismatch"),
    });
    await screen.findByRole("group", { name: "Item 2" });
    enter(/^Short description/, "My text");
    api.routes[`GET ${url}`] = pooja({
      working: revision({ shortDescription: "Their text" }),
      version: "p1-5",
    });
    await save();
    expect(await screen.findByText(/Somebody else changed this/)).toBeVisible();
    expect(screen.getByRole("button", { name: "Save draft" })).toBeDisabled();
    expect(screen.getByLabelText(/^Short description/)).toHaveValue("My text");
    expect(api.changes()).toHaveLength(1);
  });

  it.each([
    ["submitted", pooja({ working: revision({ status: "pending_approval" }) })],
    ["approved", pooja({ working: revision({ status: "approved" }) })],
    ["published", pooja({ publication: "published", live: released(), working: null })],
    ["archived", pooja({ publication: "archived" })],
  ])("offers no form for a version that is %s", async (_, value) => {
    await openEdit(value);
    expect(await screen.findByText("This version cannot be edited")).toBeVisible();
    expect(screen.queryByRole("button", { name: "Save draft" })).toBeNull();
  });
});

describe("with the portal's real cache", () => {
  it("opens the form from the page of the Pooja, with what is stored now", async () => {
    const api = serveApi(common);
    const user = userEvent.setup();
    openPortal(`/poojas/${poojaId}`, { ...asAdmin, queryClient: createQueryClient() });
    const edit = await screen.findByRole("link", { name: "Edit" });
    api.routes[`GET ${url}`] = pooja({
      working: revision({ shortDescription: "Changed meanwhile" }),
      version: "p1-5",
    });
    await user.click(edit);
    expect(await screen.findByLabelText(/^Short description/)).toHaveValue("Changed meanwhile");
  });

  it("offers a category that somebody else created after the list was opened", async () => {
    const api = serveApi({
      ...common,
      "GET /admin/pooja-categories": [],
      "GET /admin/poojas": page([]),
    });
    const user = userEvent.setup();
    openPortal("/poojas", { ...asAdmin, queryClient: createQueryClient() });
    await screen.findByText("No Poojas found");
    api.routes["GET /admin/pooja-categories"] = [category()];
    await user.click(screen.getByRole("link", { name: "New Pooja" }));
    await screen.findByRole("heading", { level: 1, name: "New Pooja" });
    await choose(user, /^Category/, "Test home rituals");
  });
});
