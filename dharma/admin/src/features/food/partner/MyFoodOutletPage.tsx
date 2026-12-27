import { zodResolver } from "@hookform/resolvers/zod";
import Alert from "@mui/material/Alert";
import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import { useState } from "react";
import { useForm } from "react-hook-form";
import { Link as RouterLink, useParams } from "react-router";

import { FormTextField } from "@/components/FormTextField";
import { PageBreadcrumbs } from "@/components/PageBreadcrumbs";
import { PageHeader } from "@/components/PageHeader";
import { applyServerFieldErrors } from "@/components/serverFieldErrors";
import { EmptyState, ErrorState, TableSkeleton } from "@/components/StateViews";
import { formatDate } from "@/features/shops/format";

import { foodPartnerApi } from "../api";
import { ChangeDialog, type CloseDialog } from "../ChangeDialog";
import { OutletStatusChip } from "../FoodChips";
import { useFoodChange, useOwnFoodBusinesses, useOwnFoodOutlet } from "../hooks";
import { labelOf, licenceRefusalLabels } from "../labels";
import { OutletProfile } from "../outlet/OutletProfile";
import { OutletSettings } from "../outlet/OutletSettings";
import {
  emptyToNull,
  isNotFound,
  outletContactSchema,
  type OutletContactValues,
  outletPermissions,
} from "../rules";
import { Facts, Section } from "../Section";
import { outletSetup } from "../setup";
import { SetupChecklist } from "../SetupChecklist";
import { formatDay } from "../time";
import type { PartnerFoodOutlet } from "../types";
import { useNotice } from "../useNotice";
import { ownMenuPath, ownOutletsPath } from "./paths";

/** One outlet for an owner or for assigned staff. */
export function MyFoodOutletPage() {
  const { outletId = "" } = useParams();
  return <OwnOutlet key={outletId} outletId={outletId} />;
}

function OwnOutlet({ outletId }: { outletId: string }) {
  const query = useOwnFoodOutlet(outletId);
  const businesses = useOwnFoodBusinesses();
  const [editing, setEditing] = useState<PartnerFoodOutlet | null>(null);
  const { notice, notify } = useNotice();
  const close: CloseDialog = (message) => {
    setEditing(null);
    notify(message);
  };

  const outlet = isNotFound(query.error) ? undefined : query.data;
  if (!outlet) {
    return (
      <>
        <PageBreadcrumbs
          parents={[{ label: "My outlets", to: "/partner/food/outlets" }]}
          current="Outlet"
        />
        {query.isPending ? (
          <TableSkeleton label="Loading the outlet" />
        ) : isNotFound(query.error) ? (
          <EmptyState
            title="Outlet not available"
            message="It does not exist, or you have no access to it."
          />
        ) : (
          <ErrorState
            title="Could not load this outlet"
            error={query.error}
            onRetry={() => void query.refetch()}
          />
        )}
      </>
    );
  }

  const business = businesses.data?.find(({ id }) => id === outlet.businessId);
  // The outlet does not say what the caller is in its business; the list of businesses does.
  const { mayManage, mayPause } = outletPermissions(business?.role);
  const { licence } = outlet;
  const { businessStatus, pause, profile, status } = outlet.outlet;
  const open = businessStatus !== "rejected";

  return (
    <>
      <PageBreadcrumbs
        parents={[{ label: "My outlets", to: ownOutletsPath(outlet.businessId) }]}
        current={profile.name}
      />
      <PageHeader
        title={profile.name}
        description={business?.displayName}
        actions={
          <Button variant="outlined" component={RouterLink} to={ownMenuPath(outletId)}>
            Menu
          </Button>
        }
      />
      <Box sx={{ mb: 2 }}>
        <OutletStatusChip status={status} paused={pause.isPaused} />
      </Box>
      {businessStatus === "suspended" ? (
        <Alert severity="error" role="note" sx={{ mb: 2 }}>
          The business is suspended, so this outlet takes no orders.
        </Alert>
      ) : null}
      <Section title="Setup">
        <SetupChecklist steps={outletSetup(outlet.outlet, licence.verified?.expiresOn ?? null)} />
      </Section>
      <OutletSettings
        outlet={outlet}
        api={foodPartnerApi}
        setDeliveryArea={foodPartnerApi.setDeliveryArea}
        mayManage={mayManage && open}
        mayPause={mayPause && open}
        notify={notify}
      />
      <OutletProfile
        outlet={outlet.outlet}
        actions={
          mayManage && open ? (
            <Button size="small" variant="outlined" onClick={() => setEditing(outlet)}>
              Change contact
            </Button>
          ) : null
        }
      />
      <Section title="FSSAI licence">
        {licence.lastRefusal ? (
          <Alert severity="warning" role="note" sx={{ mb: 2 }}>
            The last submission was refused on {formatDate(licence.lastRefusal.refusedAtUtc)}:{" "}
            {labelOf(licenceRefusalLabels, licence.lastRefusal.reason)}.
          </Alert>
        ) : null}
        <Facts
          items={[
            [
              "Verified licence",
              licence.verified
                ? `${licence.verified.number}, valid until ${formatDay(licence.verified.expiresOn)}`
                : "None",
            ],
            [
              "In review",
              licence.inReview
                ? `${licence.inReview.number}, valid until ${formatDay(licence.inReview.expiresOn)}`
                : "None",
            ],
          ]}
        />
      </Section>
      {editing ? <OutletContactDialog outlet={editing} onClose={close} /> : null}
      {notice}
    </>
  );
}

function OutletContactDialog({
  outlet,
  onClose,
}: {
  outlet: PartnerFoodOutlet;
  onClose: CloseDialog;
}) {
  const change = useFoodChange((values: OutletContactValues) =>
    foodPartnerApi.updateContact(outlet, {
      contactPhone: values.contactPhone,
      description: emptyToNull(values.description),
    }),
  );
  const { profile } = outlet.outlet;
  const form = useForm<OutletContactValues>({
    resolver: zodResolver(outletContactSchema),
    defaultValues: { contactPhone: profile.contactPhone, description: profile.description ?? "" },
  });
  return (
    <ChangeDialog
      title="Change contact and description"
      submitLabel="Save changes"
      change={change}
      onSubmit={form.handleSubmit((values) =>
        change.mutate(values, {
          onSuccess: () => onClose("Contact and description were saved."),
          onError: (error) =>
            applyServerFieldErrors(error, form.setError, ["contactPhone", "description"]),
        }),
      )}
      onClose={onClose}
    >
      <FormTextField
        control={form.control}
        name="contactPhone"
        label="Contact phone"
        type="tel"
        required
        helperText="With country code, for example +919876543210."
      />
      <FormTextField
        control={form.control}
        name="description"
        label="Description"
        multiline
        minRows={2}
        helperText="Optional. Name and address are corrected by Dharma administrators."
      />
    </ChangeDialog>
  );
}
