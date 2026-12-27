import { useSearchParams } from "react-router";

import { useOwnFoodBusinesses } from "../hooks";

/**
 * The business that the partner looks at: `?business=` of the address, but only if the server listed it
 * for this account. Any other id is never sent anywhere.
 */
export function useSelectedBusiness() {
  const [params, setParams] = useSearchParams();
  const businesses = useOwnFoodBusinesses();
  const requested = params.get("business");
  const selected = requested
    ? businesses.data?.find(({ id }) => id === requested)
    : businesses.data?.[0];
  return {
    businesses,
    selected,
    /** The address names a business that is not (or no longer) one of the caller's. */
    unavailable: Boolean(requested && businesses.data?.length && !selected),
    select: (id: string) => setParams({ business: id }),
  };
}

export type SelectedBusiness = ReturnType<typeof useSelectedBusiness>;
