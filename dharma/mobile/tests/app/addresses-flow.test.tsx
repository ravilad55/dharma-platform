import React from "react";
import { act, fireEvent, render, renderHook, waitFor, within } from "@testing-library/react-native";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";

import AddressCreateScreen from "../../app/(protected)/address-create";
import AddressSelectScreen from "../../app/(protected)/address-select";
import AddressEditScreen from "../../app/(protected)/addresses/[addressId]";
import AddressesScreen from "../../app/(protected)/addresses/index";
import { useAuthStore } from "../../src/auth/store";
import { useDeleteAddress, useSaveAddress } from "../../src/features/addresses/useAddressChanges";
import { useCheckoutStore } from "../../src/features/orders/checkoutStore";
import { useOrderReviewStore } from "../../src/features/orders/orderReviewStore";

const mockRouter = { push: jest.fn(), replace: jest.fn(), back: jest.fn(), dismissTo: jest.fn() };
let mockParams: object = {};
jest.mock("expo-router", () => ({
  useLocalSearchParams: () => mockParams,
  router: {
    push: (...args: unknown[]) => mockRouter.push(...args),
    replace: (...args: unknown[]) => mockRouter.replace(...args),
    back: () => mockRouter.back(),
    dismissTo: (...args: unknown[]) => mockRouter.dismissTo(...args),
  },
}));
jest.mock("react-native-safe-area-context", () => ({ SafeAreaView: ({ children }: { children: React.ReactNode }) => children }));
const mockApi = { getAddresses: jest.fn(), createAddress: jest.fn(), updateAddress: jest.fn(), deleteAddress: jest.fn() };
jest.mock("../../src/api/addresses", () => ({
  getAddresses: () => mockApi.getAddresses(),
  createAddress: (...args: unknown[]) => mockApi.createAddress(...args),
  updateAddress: (...args: unknown[]) => mockApi.updateAddress(...args),
  deleteAddress: (...args: unknown[]) => mockApi.deleteAddress(...args),
}));
jest.mock("expo-crypto", () => ({ randomUUID: () => "key" }));
jest.mock("expo-secure-store", () => ({ isAvailableAsync: async () => true, getItemAsync: async () => null, setItemAsync: jest.fn(), deleteItemAsync: jest.fn() }));

const address = (id: string, isDefault: boolean, extra = {}) => ({
  id, label: id, contactName: `${id} person`, contactPhone: "+911234567890", addressLine1: "Flat 1", addressLine2: null, city: "Thane", state: "MH", postalCode: "400601", country: "IN",
  latitude: 19.2, longitude: 72.9, isDefault, createdAtUtc: "", updatedAtUtc: "", ...extra,
});
const request = { label: "office", contactName: "office person", contactPhone: "+911234567890", addressLine1: "Flat 1", addressLine2: null, city: "Thane", state: "MH", postalCode: "400601", country: "in", latitude: null, longitude: null, isDefault: false };
const refusal = (status: number, code: string) => ({ isAxiosError: true, message: "x", response: { status, data: { title: "Generic title", code } } });
const timeout = { isAxiosError: true, message: "timeout", code: "ECONNABORTED" };

let queryClient: QueryClient;
const wrapper = ({ children }: { children: React.ReactNode }) => <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>;
const lock = () => useCheckoutStore.setState({ customerId: "customer-1", restore: "ready", attempt: { customerId: "customer-1", addressId: "work", idempotencyKey: "open", state: "sending" } });

beforeEach(() => {
  jest.resetAllMocks();
  mockParams = {};
  queryClient = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  useAuthStore.setState({ status: "authenticated", user: { id: "customer-1", scope: "CUSTOMER", sessionId: "s" } });
  useCheckoutStore.setState(useCheckoutStore.getInitialState(), true);
  useOrderReviewStore.getState().setSelectedAddressId(null);
  mockApi.getAddresses.mockResolvedValue([address("home", true), address("work", false)]);
});
afterEach(() => queryClient.clear());

describe("Saved Addresses", () => {
  it("shows the addresses, marks the default one and leads to adding and editing", async () => {
    const screen = await render(<AddressesScreen />, { wrapper });
    const home = within(await screen.findByTestId("address-card-home"));
    expect(home.getByText("home person")).toBeTruthy();
    expect(home.getByText("Default")).toBeTruthy();
    expect(within(screen.getByTestId("address-card-work")).queryByText("Default")).toBeNull();
    await waitFor(() => expect(screen.getByLabelText("Edit work")).not.toBeDisabled());
    await fireEvent.press(screen.getByLabelText("Edit work"));
    expect(mockRouter.push).toHaveBeenLastCalledWith("/(protected)/addresses/work");
    await fireEvent.press(screen.getByText("Add New Address"));
    expect(mockRouter.push).toHaveBeenLastCalledWith("/(protected)/address-create?from=addresses");
  });

  it("deletes only after a confirmation, and forgets the address that was chosen for the order", async () => {
    useOrderReviewStore.getState().setSelectedAddressId("work");
    mockApi.deleteAddress.mockResolvedValue(undefined);
    const screen = await render(<AddressesScreen />, { wrapper });
    await waitFor(() => expect(screen.getByLabelText("Delete work")).not.toBeDisabled());
    await fireEvent.press(screen.getByLabelText("Delete work"));
    await fireEvent.press(screen.getByTestId("address-delete-keep-work"));
    await fireEvent.press(screen.getByLabelText("Delete work"));
    expect(mockApi.deleteAddress).not.toHaveBeenCalled();
    mockApi.getAddresses.mockResolvedValue([address("home", true)]);
    await fireEvent.press(screen.getByTestId("address-delete-confirm-work"));
    await waitFor(() => expect(screen.queryByTestId("address-card-work")).toBeNull());
    expect(mockApi.deleteAddress.mock.calls).toEqual([["work"]]);
    expect(useOrderReviewStore.getState().selectedAddressId).toBeNull();
  });

  it("keeps the address and says so when it could not be deleted", async () => {
    mockApi.deleteAddress.mockRejectedValue(refusal(409, "address_concurrent"));
    const screen = await render(<AddressesScreen />, { wrapper });
    await waitFor(() => expect(screen.getByLabelText("Delete work")).not.toBeDisabled());
    await fireEvent.press(screen.getByLabelText("Delete work"));
    await fireEvent.press(screen.getByTestId("address-delete-confirm-work"));
    expect(await within(screen.getByTestId("address-card-work")).findByText("Your addresses are being changed right now. Please try again in a moment.")).toBeTruthy();
  });

  it("changes nothing while the outcome of an order is open", async () => {
    lock();
    const screen = await render(<AddressesScreen />, { wrapper });
    await screen.findByTestId("address-card-work");
    expect(screen.getByTestId("pending-order-notice")).toBeTruthy();
    expect(screen.getByLabelText("Edit work")).toBeDisabled();
    expect(screen.getByLabelText("Delete work")).toBeDisabled();
    expect(screen.queryByText("Add New Address")).toBeNull();
  });

  it("says when there are none, and can be loaded again after an error", async () => {
    mockApi.getAddresses.mockRejectedValueOnce(timeout).mockResolvedValue([]);
    const screen = await render(<AddressesScreen />, { wrapper });
    expect(await screen.findByTestId("addresses-error")).toBeTruthy();
    await fireEvent.press(screen.getByText("Try Again"));
    expect(await screen.findByTestId("addresses-empty")).toBeTruthy();
  });
});

describe("editing an address", () => {
  const edit = async (addressId: string) => {
    mockParams = { addressId };
    const screen = await render(<AddressEditScreen />, { wrapper });
    await screen.findByTestId("address-edit-form");
    return screen;
  };

  it("starts with the saved values and keeps the position while the place stays the same", async () => {
    mockApi.updateAddress.mockResolvedValue(address("work", false));
    const screen = await edit("work");
    expect(screen.getByTestId("address-contact-name").props.value).toBe("work person");
    await fireEvent.changeText(screen.getByTestId("address-contact-name"), "Asha");
    await fireEvent.press(screen.getByTestId("save-address"));
    await waitFor(() => expect(mockRouter.back).toHaveBeenCalledTimes(1));
    expect(mockApi.updateAddress).toHaveBeenCalledWith("work", expect.objectContaining({ contactName: "Asha", latitude: 19.2, longitude: 72.9, isDefault: false }));
    expect(mockApi.createAddress).not.toHaveBeenCalled();
    expect(useOrderReviewStore.getState().selectedAddressId).toBeNull();
  });

  it("drops the position of the old place", async () => {
    mockApi.updateAddress.mockResolvedValue(address("work", false));
    const screen = await edit("work");
    await fireEvent.changeText(screen.getByTestId("address-city"), "Pune");
    await fireEvent.press(screen.getByTestId("save-address"));
    await waitFor(() => expect(mockApi.updateAddress).toHaveBeenCalledWith("work", expect.objectContaining({ city: "Pune", latitude: null, longitude: null })));
  });

  it("does not offer to leave the customer without a default address", async () => {
    const screen = await edit("home");
    expect(screen.getByTestId("address-stays-default")).toBeTruthy();
    expect(screen.queryByTestId("address-is-default")).toBeNull();
  });

  it("says when the address is gone", async () => {
    mockParams = { addressId: "old" };
    expect(await (await render(<AddressEditScreen />, { wrapper })).findByTestId("address-missing")).toBeTruthy();
  });

  it("is closed while the outcome of an order is open", async () => {
    lock();
    mockParams = { addressId: "work" };
    const screen = await render(<AddressEditScreen />, { wrapper });
    expect(await screen.findByTestId("pending-order-notice")).toBeTruthy();
    expect(screen.queryByTestId("address-edit-form")).toBeNull();
  });
});

describe("adding an address", () => {
  const fill = async () => {
    const screen = await render(<AddressCreateScreen />, { wrapper });
    const values = { label: "office", "contact-name": "office person", "contact-phone": "+911234567890", "line-1": "Flat 1", city: "Thane", state: "MH", "postal-code": "400601" };
    for (const [field, value] of Object.entries(values)) await fireEvent.changeText(screen.getByTestId(`address-${field}`), value);
    await fireEvent.press(screen.getByTestId("save-address"));
    return screen;
  };
  beforeEach(() => mockApi.createAddress.mockResolvedValue(address("office", true)));

  it("goes back to the saved addresses without touching the address of the order", async () => {
    mockParams = { from: "addresses" };
    await fill();
    await waitFor(() => expect(mockRouter.back).toHaveBeenCalledTimes(1));
    expect(useOrderReviewStore.getState().selectedAddressId).toBeNull();
    expect(mockRouter.dismissTo).not.toHaveBeenCalled();
  });

  it.each([[{}, "/(protected)/order-review"], [{ from: "home" }, "/(protected)/home"]])("with %j, chooses the address and returns to %s", async (params, target) => {
    mockParams = params;
    await fill();
    await waitFor(() => expect(mockRouter.dismissTo).toHaveBeenCalledWith(target));
    expect(useOrderReviewStore.getState().selectedAddressId).toBe("office");
  });

  it("is reached from the selection with the same way back", async () => {
    mockParams = { from: "home" };
    mockApi.getAddresses.mockResolvedValue([]);
    const screen = await render(<AddressSelectScreen />, { wrapper });
    await fireEvent.press(await screen.findByText("Add Address"));
    expect(mockRouter.push).toHaveBeenCalledWith("/(protected)/address-create?from=home");
  });
});

describe("a change that is sent twice or gets no answer", () => {
  it("sends two taps once", async () => {
    mockApi.createAddress.mockReturnValue(new Promise(() => undefined));
    mockApi.deleteAddress.mockReturnValue(new Promise(() => undefined));
    const save = (await renderHook(() => useSaveAddress(null, jest.fn()), { wrapper })).result.current.save;
    const remove = (await renderHook(() => useDeleteAddress(), { wrapper })).result.current.remove;
    await act(async () => {
      save(request);
      save(request);
      remove("home");
      remove("work");
    });
    expect(mockApi.createAddress).toHaveBeenCalledTimes(1);
    expect(mockApi.deleteAddress.mock.calls).toEqual([["home"]]);
  });

  it("finds the address that was created although the answer was lost", async () => {
    const onSaved = jest.fn();
    mockApi.createAddress.mockRejectedValue(timeout);
    mockApi.getAddresses.mockResolvedValue([address("office", false)]);
    const { result } = await renderHook(() => useSaveAddress(null, onSaved), { wrapper });
    await act(async () => result.current.save(request));
    await waitFor(() => expect(onSaved).toHaveBeenCalledWith(expect.objectContaining({ id: "office" })));
  });

  it("looks again before it repeats, if the connection was gone completely", async () => {
    const onSaved = jest.fn();
    mockApi.createAddress.mockRejectedValue(timeout);
    mockApi.getAddresses.mockRejectedValueOnce(timeout).mockResolvedValue([address("office", false)]);
    const { result } = await renderHook(() => useSaveAddress(null, onSaved), { wrapper });
    await act(async () => result.current.save(request));
    await waitFor(() => expect(result.current.errorMessage).toContain("couldn't save"));
    await act(async () => result.current.save(request));
    await waitFor(() => expect(onSaved).toHaveBeenCalledTimes(1));
    expect(mockApi.createAddress).toHaveBeenCalledTimes(1);
  });

  it("does not take an address without the wanted default for the saved one, and can be sent again after a refusal", async () => {
    const onSaved = jest.fn();
    mockApi.getAddresses.mockResolvedValue([address("office", false)]);
    mockApi.createAddress.mockRejectedValueOnce(refusal(503, "x")).mockResolvedValue(address("office", true));
    const { result } = await renderHook(() => useSaveAddress(null, onSaved), { wrapper });
    await act(async () => result.current.save({ ...request, isDefault: true }));
    await waitFor(() => expect(result.current.errorMessage).not.toBeNull());
    expect(onSaved).not.toHaveBeenCalled();
    await act(async () => result.current.save({ ...request, isDefault: true }));
    await waitFor(() => expect(onSaved).toHaveBeenCalledTimes(1));
    expect(mockApi.createAddress).toHaveBeenCalledTimes(2);
  });

  it("counts an address that is already gone as deleted", async () => {
    mockApi.deleteAddress.mockRejectedValue(refusal(404, "address_not_found"));
    const { result } = await renderHook(() => useDeleteAddress(), { wrapper });
    await act(async () => result.current.remove("work"));
    await waitFor(() => expect(result.current.deletingId).toBeNull());
    expect(result.current.failed).toBeNull();
  });
});
