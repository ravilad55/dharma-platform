import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";

import { type FoodCart, getFoodCart } from "../../api/foodCart";
import { foodQuerySettings } from "./useFood";

/** Not "cart": that is the key of the Pooja Samagri cart. */
export const foodCartKey = ["food", "cart"] as const;

type Freshness = { /** Also asks if the copy in memory is only seconds old. */ askWhenOpened?: boolean };
export const useFoodCart = ({ askWhenOpened = false }: Freshness = {}) =>
  useQuery({ ...foodQuerySettings, queryKey: foodCartKey, queryFn: ({ signal }) => getFoodCart(signal), refetchOnMount: askWhenOpened ? "always" : true });

/** One change at a time. Every answer is the whole cart. After a refusal the cart is read again, because the screen may show an old one. */
export function useFoodCartChange() {
  const queryClient = useQueryClient();
  const mutation = useMutation({
    mutationKey: foodCartKey,
    networkMode: "always",
    mutationFn: async (change: () => Promise<FoodCart>) => {
      // An answer that is still on its way would bring back the cart from before the change.
      await queryClient.cancelQueries({ queryKey: foodCartKey });
      return change();
    },
    onSuccess: (cart) => queryClient.setQueryData(foodCartKey, cart),
    onError: () => void queryClient.invalidateQueries({ queryKey: foodCartKey }),
  });
  // Two quick taps can both arrive before the buttons are drawn as disabled, and adding twice would double the dish.
  const mutate: typeof mutation.mutate = (change, options) => {
    if (queryClient.isMutating({ mutationKey: foodCartKey }) === 0) mutation.mutate(change, options);
  };
  return { ...mutation, mutate };
}
