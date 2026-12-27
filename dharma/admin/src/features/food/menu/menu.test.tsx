import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";

import { noAnswer, Refusal, type Routes, serveApi } from "@/test/fakeApi";

import { asAdmin, asPartner, openPortal } from "../openPortal";
import {
  adminBusiness,
  adminOutlet,
  businessId,
  otherBusinessId,
  outletId,
  outletRow,
  partnerBusiness,
  partnerOutlet,
  secondOutletId,
} from "../testData";
import type { FoodBusinessStatus, FoodMemberRole } from "../types";
import { dish, mains, menu, sized, starters } from "./testData";

const outlet = `/partner/food/outlets/${outletId}`;
const url = `${outlet}/menu`;
const get = `GET ${url}`;
const second = { ...outletRow({ id: secondOutletId, name: "Lake View" }) };

function open(
  routes: Routes = {},
  {
    role = "owner",
    businessStatus = "approved",
  }: { role?: FoodMemberRole; businessStatus?: FoodBusinessStatus } = {},
) {
  const api = serveApi({
    "GET /partner/food/businesses": [partnerBusiness({ role })],
    [`GET /partner/food/businesses/${businessId}/outlets`]: [outletRow(), second],
    [`GET ${outlet}`]: partnerOutlet({ businessStatus }),
    [get]: menu(),
    ...routes,
  });
  const user = userEvent.setup();
  return { api, user, ...openPortal(url, asPartner) };
}

const loaded = () => screen.findByRole("heading", { name: "Paneer Tikka" });
const dialog = async () => within(await screen.findByRole("dialog"));
const button = (name: string | RegExp) => screen.getByRole("button", { name });
type User = ReturnType<typeof userEvent.setup>;
async function choose(user: User, menuName: string, action: string) {
  await user.click(button(menuName));
  await user.click(await screen.findByRole("menuitem", { name: action }));
  return dialog();
}
const noMenu = new Refusal(404, "menu_not_found");

describe("looking at a menu", () => {
  it("shows prices, sizes, add-ons, what is sold out, and whose statement 'vegetarian' is", async () => {
    const { api } = open();
    await loaded();
    expect(screen.getByRole("heading", { level: 1, name: "Menu of Station Road" })).toBeVisible();
    expect(screen.getByText(/draft and not visible to customers/)).toBeVisible();
    expect(screen.getByText("All prices include applicable taxes.")).toBeVisible();
    expect(screen.getByText("₹240.50")).toBeVisible();
    const sizes = within(screen.getByRole("list", { name: "Sizes of Veg Biryani" }));
    expect(sizes.getAllByRole("listitem").map((entry) => entry.textContent)).toEqual([
      "Half: ₹150",
      "Full: ₹250 (sold out)",
    ]);
    expect(screen.getByText("Dips (optional, up to 2)")).toBeVisible();
    expect(screen.getByText("Raita: +₹0")).toBeVisible();
    expect(screen.getAllByText(/^Confirmed as vegetarian by the partner on/)).toHaveLength(2);
    expect(document.body).not.toHaveTextContent(/certified/i);
    expect(api.unexpected).toEqual([]);
  });

  it("goes through the categories", async () => {
    const { user } = open();
    await loaded();
    const navigation = within(screen.getByRole("navigation", { name: "Menu categories" }));
    expect(navigation.getByRole("button", { name: /Starters/ })).toHaveAttribute("aria-current");
    await user.click(navigation.getByRole("button", { name: /Mains/ }));
    expect(navigation.getByRole("button", { name: /Mains/ })).toHaveAttribute("aria-current");
    expect(screen.getByRole("heading", { name: "Mains" })).toBeVisible();
    expect(screen.getByText("No dishes in this category")).toBeVisible();
    expect(screen.queryByText("Paneer Tikka")).toBeNull();
  });

  it("can be reached from the outlet", async () => {
    serveApi({
      "GET /partner/food/businesses": [partnerBusiness()],
      [`GET ${outlet}`]: partnerOutlet(),
    });
    openPortal(outlet, asPartner);
    expect(await screen.findByRole("link", { name: "Menu" })).toHaveAttribute("href", url);
  });

  it("lets a failed menu be loaded again", async () => {
    const { api, user } = open({ [get]: new Refusal(500) });
    expect(await screen.findByText("Could not load the menu")).toBeVisible();
    api.routes[get] = menu();
    await user.click(button("Try again"));
    await loaded();
  });

  it("shows nothing of an outlet that is not available", async () => {
    open({
      [`GET ${outlet}`]: new Refusal(404, "outlet_not_found"),
      [get]: new Refusal(404, "outlet_not_found"),
    });
    expect(await screen.findByText("Outlet not available")).toBeVisible();
    expect(screen.queryByRole("button", { name: "Start a menu" })).toBeNull();
  });
});

describe("roles", () => {
  it("lets kitchen staff change what is sold out, and nothing else", async () => {
    open({}, { role: "kitchen_staff" });
    await loaded();
    expect(button("Availability of Paneer Tikka")).toBeVisible();
    for (const name of [/^New /, /^Edit /, /^Order /, /ublish$/, /ctions for/]) {
      expect(screen.queryByRole("button", { name })).toBeNull();
    }
  });

  it("offers kitchen staff no menu to start", async () => {
    open({ [get]: noMenu }, { role: "kitchen_staff" });
    expect(await screen.findByText("An owner or manager has to create it.")).toBeVisible();
    expect(screen.queryByRole("button", { name: /start|copy/i })).toBeNull();
  });

  it("offers a manager everything of an assigned outlet", async () => {
    open({}, { role: "manager" });
    await loaded();
    expect(button("Publish")).toBeVisible();
    expect(button("New dish")).toBeVisible();
    expect(button("Edit Paneer Tikka")).toBeVisible();
  });

  it("changes nothing for a rejected business", async () => {
    open({}, { businessStatus: "rejected" });
    await loaded();
    expect(screen.getByText(/application of this business was rejected/)).toBeVisible();
    expect(screen.queryByRole("button", { name: /New|Edit|Availability|Publish/ })).toBeNull();
  });

  it("lets administrators look at a menu without any action", async () => {
    const page = `/food/businesses/${businessId}/outlets/${outletId}`;
    const api = serveApi({
      [`GET /admin/food/businesses/${businessId}`]: adminBusiness(),
      [`GET /admin/food/outlets/${outletId}`]: adminOutlet(),
      [`GET /admin/food/outlets/${outletId}/menu`]: menu(),
    });
    openPortal(`${page}/menu`, asAdmin);
    await loaded();
    const main = within(screen.getByRole("main"));
    expect(main.getAllByRole("button").map((entry) => entry.textContent)).toEqual([
      "Starters2 dishes",
      "Mains0 dishes",
    ]);
    expect(api.unexpected).toEqual([]);
  });

  it("does not show administrators a menu under the wrong business", async () => {
    serveApi({
      [`GET /admin/food/businesses/${otherBusinessId}`]: adminBusiness({ id: otherBusinessId }),
      [`GET /admin/food/outlets/${outletId}`]: adminOutlet(),
      [`GET /admin/food/outlets/${outletId}/menu`]: menu(),
    });
    openPortal(`/food/businesses/${otherBusinessId}/outlets/${outletId}/menu`, asAdmin);
    expect(await screen.findByText("Outlet not found")).toBeVisible();
    expect(screen.queryByText("Paneer Tikka")).toBeNull();
  });
});

describe("switching outlets", () => {
  it("shows nothing of the outlet before, not even while the next one loads", async () => {
    let answer: (value: unknown) => void = () => undefined;
    const other = `/partner/food/outlets/${secondOutletId}`;
    const { user, router } = open({
      [`GET ${other}`]: partnerOutlet({}, { id: secondOutletId }),
      [`GET ${other}/menu`]: () => new Promise((resolve) => (answer = resolve)),
    });
    await loaded();
    await user.click(await screen.findByRole("combobox", { name: "Outlet" }));
    await user.click(await screen.findByRole("option", { name: "Lake View" }));
    await screen.findByRole("status", { name: "Loading the menu" });
    expect(router.state.location.pathname).toBe(`${other}/menu`);
    expect(screen.queryByText("Paneer Tikka")).toBeNull();
    answer(menu({ outletId: secondOutletId, items: [dish({ name: "Idli" })] }));
    expect(await screen.findByRole("heading", { name: "Idli" })).toBeVisible();
    expect(screen.queryByText("Paneer Tikka")).toBeNull();
  });
});

describe("starting, copying and publishing", () => {
  it("starts an empty menu", async () => {
    const { api, user } = open({
      [get]: noMenu,
      [`POST ${url}`]: { status: "draft", version: "n1-1" },
    });
    await user.click(await screen.findByRole("button", { name: "Start a menu" }));
    api.routes[get] = menu({ categories: [], items: [] });
    await user.click((await dialog()).getByRole("button", { name: "Start" }));
    expect(await screen.findByText("This menu is empty")).toBeVisible();
    expect(button("Copy from another outlet")).toBeVisible();
  });

  it("copies from another outlet of the business, only with the confirmation", async () => {
    const { api, user } = open({
      [get]: noMenu,
      [`POST ${url}/copy`]: { status: "draft", version: "n1-1" },
    });
    await user.click(await screen.findByRole("button", { name: "Copy from another outlet" }));
    const form = await dialog();
    await user.click(form.getByRole("combobox", { name: /copy from/i }));
    const options = await screen.findAllByRole("option");
    expect(options.map((option) => option.textContent)).toEqual(["Lake View, Pune"]);
    await user.click(options[0]!);
    expect(form.getByRole("button", { name: "Copy menu" })).toBeDisabled();
    await user.click(form.getByRole("checkbox"));
    api.routes[get] = menu();
    await user.click(form.getByRole("button", { name: "Copy menu" }));
    await loaded();
    expect(api.changes().map(({ body }) => body)).toEqual([
      { sourceOutletId: secondOutletId, vegetarianConfirmed: true },
    ]);
  });

  it("offers no copy over a menu with content", async () => {
    open();
    await loaded();
    expect(screen.queryByRole("button", { name: /copy/i })).toBeNull();
  });

  it("does not send a copy twice when no answer arrived", async () => {
    const { api, user } = open({ [get]: noMenu, [`POST ${url}/copy`]: noAnswer });
    await user.click(await screen.findByRole("button", { name: "Copy from another outlet" }));
    const form = await dialog();
    await user.click(form.getByRole("combobox", { name: /copy from/i }));
    await user.click(await screen.findByRole("option"));
    await user.click(form.getByRole("checkbox"));
    await user.click(form.getByRole("button", { name: "Copy menu" }));
    expect(await form.findByText(/may have been saved already/)).toBeVisible();
    expect(form.getByRole("button", { name: "Copy menu" })).toBeDisabled();
    expect(api.changes()).toHaveLength(1);
  });

  it("publishes and unpublishes the version that was shown", async () => {
    const { api, user } = open({
      [`POST ${url}/publish`]: { status: "published", version: "n1-4" },
      [`POST ${url}/unpublish`]: { status: "draft", version: "n1-5" },
    });
    await loaded();
    await user.click(button("Publish"));
    api.routes[get] = menu({ status: "published", version: "n1-4" });
    await user.click((await dialog()).getByRole("button", { name: "Publish" }));
    await user.click(await screen.findByRole("button", { name: "Unpublish" }));
    expect(screen.getByText(/every change counts as soon as it is saved/)).toBeVisible();
    await user.click((await dialog()).getByRole("button", { name: "Unpublish" }));
    await waitFor(() => expect(api.changes()).toHaveLength(2));
    expect(api.changes().map(({ ifMatch }) => ifMatch)).toEqual(['"n1-3"', '"n1-4"']);
  });

  it("says why a menu cannot be published", async () => {
    const { user } = open({
      [get]: menu({ items: [] }),
      [`POST ${url}/publish`]: new Refusal(409, "menu_nothing_to_publish"),
    });
    expect(await screen.findByText(/it needs an active dish in an active category/)).toBeVisible();
    await user.click(button("Publish"));
    const form = await dialog();
    await user.click(form.getByRole("button", { name: "Publish" }));
    expect(await form.findByText(/needs at least one active dish/)).toBeVisible();
  });
});

describe("categories", () => {
  it("creates one and opens it", async () => {
    const drinks = { ...starters, id: "cat-3", name: "Drinks" };
    const { api, user } = open({ [`POST ${url}/categories`]: drinks });
    await loaded();
    await user.click(button("New category"));
    const form = await dialog();
    await user.click(form.getByRole("button", { name: "Add category" }));
    expect(await form.findByText("Name is required.")).toBeVisible();
    expect(api.changes()).toEqual([]);
    await user.type(form.getByLabelText(/^Name/), "Drinks");
    api.routes[get] = menu({ categories: [starters, mains, drinks] });
    await user.click(form.getByRole("button", { name: "Add category" }));
    expect(await screen.findByRole("heading", { name: "Drinks" })).toBeVisible();
    expect(api.changes()[0]!.body).toEqual({ name: "Drinks", description: null, isActive: true });
  });

  it("shows a taken name at the field", async () => {
    const { user } = open({
      [`PUT ${url}/categories/cat-1`]: new Refusal(409, "menu_name_taken", {
        errors: { name: ["Another category has this name."] },
      }),
    });
    await loaded();
    const form = await choose(user, "Actions for category Starters", "Edit category");
    await user.click(form.getByRole("button", { name: "Save category" }));
    expect(await form.findByText("Another category has this name.")).toBeVisible();
  });

  it("orders them with the keyboard, and keeps the focus on a usable button", async () => {
    const { api, user } = open({
      [`PUT ${url}/category-order`]: { status: "draft", version: "n1-4" },
    });
    await loaded();
    await user.click(button("Order categories"));
    const form = await dialog();
    expect(form.getByRole("button", { name: "Save order" })).toBeDisabled();
    form.getByRole("button", { name: "Move Mains up" }).focus();
    await user.keyboard("{Enter}");
    await waitFor(() =>
      expect(form.getByRole("button", { name: "Move Mains down" })).toHaveFocus(),
    );
    await user.click(form.getByRole("button", { name: "Save order" }));
    await waitFor(() => expect(api.changes()).toHaveLength(1));
    expect(api.changes()[0]).toMatchObject({
      ifMatch: '"n1-3"',
      body: { ids: ["cat-2", "cat-1"] },
    });
  });

  it("orders the dishes of one category", async () => {
    const { api, user } = open({
      [`PUT ${url}/categories/cat-1/item-order`]: { status: "draft", version: "n1-4" },
    });
    await loaded();
    const form = await choose(user, "Actions for category Starters", "Order dishes");
    await user.click(form.getByRole("button", { name: "Move Paneer Tikka down" }));
    await user.click(form.getByRole("button", { name: "Save order" }));
    await waitFor(() => expect(api.changes()).toHaveLength(1));
    expect(api.changes()[0]!.body).toEqual({ ids: ["dish-2", "dish-1"] });
  });

  it("explains why a category with dishes stays", async () => {
    const { api, user } = open({
      [`DELETE ${url}/categories/cat-1`]: new Refusal(409, "menu_category_not_empty"),
    });
    await loaded();
    const form = await choose(user, "Actions for category Starters", "Delete category");
    await user.click(form.getByRole("button", { name: "Delete category" }));
    expect(await form.findByText(/still has dishes/)).toBeVisible();
    expect(api.changes()[0]!.ifMatch).toBe('"c1-1"');
  });
});

describe("dishes", () => {
  it("creates one with sizes and add-ons in a single request", async () => {
    const { api, user } = open({ [`POST ${url}/items`]: sized({ id: "new", name: "Thali" }) });
    await loaded();
    await user.click(button("New dish"));
    const form = await dialog();
    await user.type(form.getAllByLabelText(/^Name/)[0]!, "Thali");
    await user.click(form.getByRole("radio", { name: "Sizes" }));
    await user.click(form.getByRole("button", { name: "Add a size" }));
    await user.click(form.getByRole("button", { name: "Add a size" }));
    const part = (name: string) => within(form.getByRole("group", { name }));
    await user.type(part("Size 1").getByLabelText(/Name/), "Large");
    await user.type(part("Size 1").getByLabelText(/Price/), "300");
    await user.type(part("Size 2").getByLabelText(/Name/), "Small");
    await user.type(part("Size 2").getByLabelText(/Price/), "199.99");
    await user.click(form.getByRole("button", { name: "Move Size 2 up" }));
    await user.click(form.getByRole("button", { name: "Add a group" }));
    await user.type(form.getByLabelText(/Group name/), "Breads");
    await user.type(part("Add-on 1").getByLabelText(/Name/), "Roti");
    await user.type(part("Add-on 1").getByLabelText(/Extra/), "0");
    await user.click(form.getByRole("checkbox", { name: /no meat, fish or eggs/ }));
    await user.click(form.getByRole("button", { name: "Add dish" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(api.changes()).toHaveLength(1);
    expect(api.changes()[0]!.body).toEqual({
      categoryId: "cat-1",
      name: "Thali",
      description: null,
      isActive: true,
      dietaryMark: "vegetarian",
      vegetarianConfirmed: true,
      priceMinor: null,
      variants: [
        { name: "Small", priceMinor: 19999 },
        { name: "Large", priceMinor: 30000 },
      ],
      addOnGroups: [
        { name: "Breads", minChoices: 0, maxChoices: 1, addOns: [{ name: "Roti", priceMinor: 0 }] },
      ],
    });
  });

  it("wants a valid price and the confirmation again for each edit", async () => {
    const { api, user } = open({ [`PUT ${url}/items/dish-1`]: dish() });
    await loaded();
    await user.click(button("Edit Paneer Tikka"));
    const form = await dialog();
    const price = form.getByLabelText(/Price in/);
    expect(price).toHaveValue("240.50");
    await user.clear(price);
    await user.type(price, "0");
    await user.click(form.getByRole("button", { name: "Save dish" }));
    expect(await form.findByText("The price must be more than zero.")).toBeVisible();
    expect(form.getByText("Confirm this to save the dish.")).toBeVisible();
    expect(api.changes()).toEqual([]);
    await user.clear(price);
    await user.type(price, "250");
    await user.click(form.getByRole("checkbox", { name: /no meat/ }));
    await user.click(form.getByRole("button", { name: "Save dish" }));
    await waitFor(() => expect(api.changes()).toHaveLength(1));
    expect(api.changes()[0]).toMatchObject({
      ifMatch: '"i1-1"',
      body: { priceMinor: 25000, variants: [], vegetarianConfirmed: true },
    });
  });

  it("puts the server's messages at the nested fields", async () => {
    const { user } = open({
      [`PUT ${url}/items/dish-2`]: new Refusal(400, "food_request_invalid", {
        errors: { "addOnGroups[0].addOns[1].priceMinor": ["Too expensive."] },
      }),
    });
    await loaded();
    await user.click(button("Edit Veg Biryani"));
    const form = await dialog();
    await user.click(form.getByRole("checkbox", { name: /no meat/ }));
    await user.click(form.getByRole("button", { name: "Save dish" }));
    expect(
      await within(form.getByRole("group", { name: "Add-on 2" })).findByText("Too expensive."),
    ).toBeVisible();
  });

  it("does not overwrite somebody else's change", async () => {
    const { api, user } = open({
      [`PUT ${url}/items/dish-1`]: new Refusal(412, "version_mismatch"),
    });
    await loaded();
    await user.click(button("Edit Paneer Tikka"));
    const form = await dialog();
    await user.click(form.getByRole("checkbox", { name: /no meat/ }));
    api.routes[get] = menu({ items: [dish({ name: "Paneer Tikka XL", version: "i1-2" })] });
    await user.click(form.getByRole("button", { name: "Save dish" }));
    expect(await form.findByText(/Somebody else changed this/)).toBeVisible();
    expect(form.getByRole("button", { name: "Save dish" })).toBeDisabled();
    await user.click(form.getByRole("button", { name: "Show the latest" }));
    expect(await screen.findByRole("heading", { name: "Paneer Tikka XL" })).toBeVisible();
    expect(api.changes()).toHaveLength(1);
  });

  it("asks before it throws typed text away", async () => {
    const { user } = open();
    await loaded();
    await user.click(button("New dish"));
    const form = await dialog();
    await user.type(form.getByLabelText(/^Name/), "Thali");
    await user.keyboard("{Escape}");
    expect(await form.findByText("Your changes are not saved.")).toBeVisible();
    await user.click(form.getByRole("button", { name: "Keep editing" }));
    expect(form.getByLabelText(/^Name/)).toHaveValue("Thali");
    await user.click(form.getByRole("button", { name: "Cancel" }));
    await user.click(await form.findByRole("button", { name: "Discard" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
  });

  it("deletes one after a question", async () => {
    const { api, user } = open({
      [`DELETE ${url}/items/dish-1`]: { status: "draft", version: "n1-4" },
    });
    await loaded();
    const form = await choose(user, "More actions for Paneer Tikka", "Delete dish");
    api.routes[get] = menu({ items: [sized()] });
    await user.click(form.getByRole("button", { name: "Delete dish" }));
    await waitFor(() => expect(screen.queryByRole("heading", { name: "Paneer Tikka" })).toBeNull());
    expect(api.changes()[0]!.ifMatch).toBe('"i1-1"');
  });
});

describe("pictures", () => {
  const png = new File(["x"], "dish.png", { type: "image/png" });

  it("sends a chosen picture, and refuses other files before sending", async () => {
    const { api } = open({ [`PUT ${url}/items/dish-1/image`]: dish({ version: "i1-2" }) });
    const user = userEvent.setup({ applyAccept: false });
    await loaded();
    const form = await choose(user, "More actions for Paneer Tikka", "Add picture");
    const input = form.getByLabelText(/^Picture/);
    await user.upload(input, new File(["x"], "menu.pdf", { type: "application/pdf" }));
    expect(await form.findByText("Use a JPEG, PNG or WebP image.")).toBeVisible();
    expect(form.getByRole("button", { name: "Upload picture" })).toBeDisabled();
    await user.upload(input, png);
    await user.click(form.getByRole("button", { name: "Upload picture" }));
    await waitFor(() => expect(api.changes()).toHaveLength(1));
    expect(api.changes()[0]!.ifMatch).toBe('"i1-1"');
    expect(((api.changes()[0]!.body as FormData).get("file") as File).name).toBe("dish.png");
  });

  it.each([
    ["image_unreadable", /damaged or cannot be read/],
    ["image_dimensions", /at least 200 × 200/],
    ["image_animated", /does not move/],
  ])("explains why the server refuses a picture: %s", async (code, text) => {
    const { user } = open({ [`PUT ${url}/items/dish-1/image`]: new Refusal(400, code) });
    await loaded();
    const form = await choose(user, "More actions for Paneer Tikka", "Add picture");
    const input = form.getByLabelText(/^Picture/);
    expect(input).toHaveAccessibleDescription(/other hidden details are removed/);
    await user.upload(input, png);
    await user.click(form.getByRole("button", { name: "Upload picture" }));
    expect(within(await form.findByRole("alert")).getByText(text)).toBeVisible();
  });

  it("says so when pictures cannot be stored, and the menu keeps working", async () => {
    const { user } = open({
      [`PUT ${url}/items/dish-1/image`]: new Refusal(503, "image_storage_unavailable"),
    });
    await loaded();
    const form = await choose(user, "More actions for Paneer Tikka", "Add picture");
    await user.upload(form.getByLabelText(/^Picture/), png);
    await user.click(form.getByRole("button", { name: "Upload picture" }));
    expect(await form.findByText(/Image uploads are not available right now/)).toBeVisible();
    await user.click(form.getByRole("button", { name: "Cancel" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(button("Edit Paneer Tikka")).toBeEnabled();
  });
});

describe("availability", () => {
  const path = `PUT ${url}/items/dish-2/availability`;

  it("saves each switch at once and goes on with the version of the answer", async () => {
    const [half, full] = sized().variants;
    const { api, user } = open(
      {
        [path]: sized({
          variants: [{ ...half!, isSoldOut: true }, full!],
          isOrderable: false,
          availabilityVersion: "s1-8",
        }),
      },
      { role: "kitchen_staff" },
    );
    await loaded();
    await user.click(button("Availability of Veg Biryani"));
    const form = await dialog();
    await user.click(form.getByRole("switch", { name: "Half available" }));
    expect(await form.findByText(/cannot order this dish: All sizes sold out/)).toBeVisible();
    await user.click(form.getByRole("switch", { name: "Raita available" }));
    await waitFor(() => expect(api.changes()).toHaveLength(2));
    expect(api.changes().map(({ ifMatch, body }) => [ifMatch, body])).toEqual([
      ['"s1-7"', { target: "variant", id: "size-1", soldOut: true }],
      ['"s1-8"', { target: "add_on", id: "add-1", soldOut: true }],
    ]);
  });

  it.each([
    ["somebody else was first", new Refusal(412, "version_mismatch"), /Somebody else changed/],
    ["no answer arrived", noAnswer, /may have been saved already/],
  ])("sends nothing more when %s", async (_, answer, message) => {
    const { api, user } = open({ [path]: answer });
    await loaded();
    await user.click(button("Availability of Veg Biryani"));
    const form = await dialog();
    await user.click(form.getByRole("switch", { name: "Whole dish available" }));
    expect(await form.findByText(message)).toBeVisible();
    for (const entry of form.getAllByRole("switch")) expect(entry).toBeDisabled();
    expect(form.getByRole("switch", { name: "Whole dish available" })).toBeChecked();
    expect(api.changes()).toHaveLength(1);
  });
});
