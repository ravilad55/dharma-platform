import { useRef } from "react";
import { useMutation, useQueryClient } from "@tanstack/react-query";

import { createAddress, type CreateAddressRequest, type CustomerAddress, deleteAddress, getAddresses, updateAddress } from "../../api/addresses";
import { getErrorStatus } from "../../api/errors";
import { useOrderReviewStore } from "../orders/orderReviewStore";
import { getAddressErrorMessage, isUnclear } from "./addressErrors";

const same = (a?: string | null, b?: string | null) => (a ?? "").trim() === (b ?? "").trim();

const isSaved = (saved: CustomerAddress, sent: CreateAddressRequest) =>
  (["label", "contactName", "contactPhone", "addressLine1", "addressLine2", "city", "state", "postalCode"] as const).every((field) => same(saved[field], sent[field])) &&
  same(saved.country, sent.country.toUpperCase()) &&
  (saved.isDefault || !sent.isDefault);

/** Saves a new address, or changes the one with the given id. */
export function useSaveAddress(addressId: string | null, onSaved: (address: CustomerAddress) => void) {
  const queryClient = useQueryClient();
  // Saving twice would create the address twice, and a second tap can come before the button is drawn as disabled.
  const saving = useRef(false);
  const unsettled = useRef(false);
  const mutation = useMutation({
    mutationFn: async (request: CreateAddressRequest) => {
      // The server has no key for repetitions here. After a request without a clear answer, look whether it has the address.
      const findSaved = async () => (await getAddresses()).find((address) => (!addressId || address.id === addressId) && isSaved(address, request));
      if (unsettled.current) {
        const saved = await findSaved();
        if (saved) return saved;
        unsettled.current = false;
      }
      try {
        return addressId ? await updateAddress(addressId, request) : await createAddress(request);
      } catch (error) {
        unsettled.current = isUnclear(error);
        const saved = unsettled.current ? await findSaved().catch(() => undefined) : undefined;
        if (!saved) throw error;
        return saved;
      }
    },
    onSuccess: async (address) => {
      await queryClient.invalidateQueries({ queryKey: ["addresses"] });
      onSaved(address);
    },
    onError: (error) => {
      saving.current = false;
      if (getErrorStatus(error) === 404) void queryClient.invalidateQueries({ queryKey: ["addresses"] });
    },
  });
  return {
    saving: mutation.isPending,
    errorMessage: mutation.isError ? getAddressErrorMessage(mutation.error, "save") : null,
    save: (request: CreateAddressRequest) => {
      if (saving.current) return;
      saving.current = true;
      mutation.mutate(request);
    },
  };
}

/** Deletes one address at a time. An address that is gone already counts as deleted. */
export function useDeleteAddress() {
  const queryClient = useQueryClient();
  const deleting = useRef(false);
  const mutation = useMutation({
    mutationFn: (addressId: string) =>
      deleteAddress(addressId).catch((error: unknown) => {
        if (getErrorStatus(error) !== 404) throw error;
      }),
    onSuccess: (_, addressId) => {
      queryClient.setQueryData<CustomerAddress[]>(["addresses"], (addresses) => addresses?.filter((address) => address.id !== addressId));
      const { selectedAddressId, setSelectedAddressId } = useOrderReviewStore.getState();
      if (selectedAddressId === addressId) setSelectedAddressId(null);
    },
    onSettled: async () => {
      await queryClient.invalidateQueries({ queryKey: ["addresses"] });
      deleting.current = false;
    },
  });
  return {
    deletingId: mutation.isPending ? mutation.variables : null,
    failed: mutation.isError ? { addressId: mutation.variables, message: getAddressErrorMessage(mutation.error, "delete") } : null,
    remove: (addressId: string) => {
      if (deleting.current) return;
      deleting.current = true;
      mutation.mutate(addressId);
    },
  };
}
