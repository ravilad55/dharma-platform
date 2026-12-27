import Link from "@mui/material/Link";
import { Link as RouterLink } from "react-router";

import { DataTable, type DataTableColumn } from "@/components/DataTable";

import { OutletStatusChip } from "./FoodChips";
import { labelOf, outletKindLabels } from "./labels";
import { formatDay } from "./time";
import type { FoodOutletListItem } from "./types";

function licenceOf(outlet: FoodOutletListItem): string {
  const verified = outlet.licenceExpiresOn
    ? `Valid until ${formatDay(outlet.licenceExpiresOn)}`
    : "Not verified";
  return outlet.licenceInReview ? `${verified}, one in review` : verified;
}

/** The outlets of one business, for administrators and members. */
export function OutletTable({
  outlets,
  pathOf,
  emptyMessage,
}: {
  outlets: {
    data?: FoodOutletListItem[];
    error: unknown;
    isPending: boolean;
    isFetching: boolean;
    refetch: () => unknown;
  };
  pathOf: (outlet: FoodOutletListItem) => string;
  emptyMessage: string;
}) {
  const columns: DataTableColumn<FoodOutletListItem>[] = [
    {
      id: "name",
      header: "Outlet",
      cell: (outlet) => (
        <Link
          component={RouterLink}
          to={pathOf(outlet)}
          underline="hover"
          sx={{ fontWeight: 600, overflowWrap: "anywhere" }}
        >
          {outlet.name}
        </Link>
      ),
    },
    { id: "kind", header: "Kind", cell: (outlet) => labelOf(outletKindLabels, outlet.kind) },
    { id: "city", header: "City", cell: (outlet) => outlet.city },
    {
      id: "status",
      header: "Status",
      cell: (outlet) => (
        <OutletStatusChip
          status={outlet.status}
          archived={outlet.isArchived}
          paused={outlet.isPaused}
        />
      ),
    },
    { id: "licence", header: "FSSAI licence", cell: licenceOf },
  ];
  return (
    <DataTable
      label="Outlets"
      columns={columns}
      rows={outlets.data}
      getRowId={(outlet) => outlet.id}
      isPending={outlets.isPending}
      isFetching={outlets.isFetching}
      error={outlets.error}
      onRetry={() => void outlets.refetch()}
      emptyTitle="No outlets"
      emptyMessage={emptyMessage}
    />
  );
}
