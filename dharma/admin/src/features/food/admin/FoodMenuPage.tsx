import { useState } from "react";
import { useParams } from "react-router";

import { getErrorCode } from "@/api/errors";
import { PageBreadcrumbs } from "@/components/PageBreadcrumbs";
import { PageHeader } from "@/components/PageHeader";
import { EmptyState, ErrorState, TableSkeleton } from "@/components/StateViews";

import { useFoodBusiness, useFoodOutlet } from "../hooks";
import { useMenuAsAdmin } from "../menu/hooks";
import { MenuView } from "../menu/MenuView";
import { isNotFound } from "../rules";
import { businessesPath, businessPath, outletPath } from "./paths";

/** The menu of an outlet for administrators, who look at it but never change it. */
export function FoodMenuPage() {
  const { businessId = "", outletId = "" } = useParams();
  return <OutletMenu key={outletId} businessId={businessId} outletId={outletId} />;
}

function OutletMenu({ businessId, outletId }: { businessId: string; outletId: string }) {
  const outletQuery = useFoodOutlet(outletId);
  const business = useFoodBusiness(businessId);
  const query = useMenuAsAdmin(outletId);
  const [selectedId, setSelectedId] = useState<string | null>(null);

  const found = isNotFound(outletQuery.error) ? undefined : outletQuery.data;
  // As on the page of the outlet: never under the name of another business.
  const outlet = found?.businessId === businessId ? found : undefined;
  const menu = isNotFound(query.error) ? undefined : query.data;
  const failed = outlet ? query : outletQuery;
  const name = outlet?.outlet.profile.name;

  return (
    <>
      <PageBreadcrumbs
        parents={[
          { label: "Food businesses", to: businessesPath },
          { label: business.data?.names.displayName ?? "Business", to: businessPath(businessId) },
          ...(name ? [{ label: name, to: outletPath(businessId, outletId) }] : []),
        ]}
        current="Menu"
      />
      {outlet ? (
        <PageHeader
          title={`Menu of ${name}`}
          description="Partners manage and publish their menus themselves. You can look at this one, but not change it."
        />
      ) : null}
      {outlet && menu ? (
        <MenuView menu={menu} selectedId={selectedId} onSelect={setSelectedId} />
      ) : failed.isPending ? (
        <TableSkeleton label="Loading the menu" />
      ) : !outlet && (found || isNotFound(outletQuery.error)) ? (
        <EmptyState title="Outlet not found" message="This business has no such outlet." />
      ) : getErrorCode(query.error) === "menu_not_found" ? (
        <EmptyState title="No menu yet" message="The partner has not created a menu." />
      ) : (
        <ErrorState
          title="Could not load the menu"
          error={failed.error}
          onRetry={() => void failed.refetch()}
        />
      )}
    </>
  );
}
