import Alert from "@mui/material/Alert";
import Button from "@mui/material/Button";
import Card from "@mui/material/Card";
import MenuItem from "@mui/material/MenuItem";
import TextField from "@mui/material/TextField";
import type { ReactNode } from "react";

import { EmptyState, ErrorState, TableSkeleton } from "@/components/StateViews";

import { labelOf, memberRoleLabels } from "../labels";
import type { PartnerFoodBusiness } from "../types";
import type { SelectedBusiness } from "./useSelectedBusiness";

/** Loads the caller's businesses, offers a choice when there are several, and explains when there is none. */
export function PartnerBusinessGate({
  selection: { businesses, selected, unavailable, select },
  children,
}: {
  selection: SelectedBusiness;
  children: (business: PartnerFoodBusiness) => ReactNode;
}) {
  if (businesses.isPending) return <TableSkeleton label="Loading your businesses" />;
  // After a failed refresh nothing older is shown: the access may have been the reason for the failure.
  if (businesses.isError) {
    return <ErrorState error={businesses.error} onRetry={() => void businesses.refetch()} />;
  }
  const own = businesses.data;
  if (own.length === 0) return <NoMembership />;
  return (
    <>
      {own.length > 1 ? (
        <Card sx={{ p: 2, mb: 2 }}>
          <TextField
            label="Business"
            select
            size="small"
            value={selected?.id ?? ""}
            onChange={(event) => select(event.target.value)}
            sx={{ maxWidth: 480 }}
          >
            {own.map((business) => (
              <MenuItem key={business.id} value={business.id}>
                {business.displayName} ({labelOf(memberRoleLabels, business.role)})
              </MenuItem>
            ))}
          </TextField>
        </Card>
      ) : null}
      {unavailable ? (
        <Alert
          severity="warning"
          action={
            <Button color="inherit" size="small" onClick={() => select(own[0]!.id)}>
              Open {own[0]!.displayName}
            </Button>
          }
        >
          This business is not available to you.
        </Alert>
      ) : null}
      {selected ? children(selected) : null}
    </>
  );
}

export function NoMembership() {
  return (
    <EmptyState
      title="No access to a food business"
      message="Your account is no active member of a food business. If you expected access, contact Dharma support."
    />
  );
}
