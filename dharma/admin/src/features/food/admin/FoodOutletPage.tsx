import Alert from "@mui/material/Alert";
import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import Stack from "@mui/material/Stack";
import { useState } from "react";
import { Link as RouterLink, useParams } from "react-router";

import { PageBreadcrumbs } from "@/components/PageBreadcrumbs";
import { PageHeader } from "@/components/PageHeader";
import { EmptyState, ErrorState, TableSkeleton } from "@/components/StateViews";
import { formatDateTime } from "@/features/shops/format";

import { foodAdminApi } from "../api";
import { type CloseDialog, ConfirmChange } from "../ChangeDialog";
import { DecisionDialog } from "../DecisionDialog";
import { BusinessStatusChip, OutletStatusChip } from "../FoodChips";
import { useFoodBusiness, useFoodOutlet } from "../hooks";
import { archiveReasonLabels, labelOf } from "../labels";
import { OutletProfile } from "../outlet/OutletProfile";
import { OutletSettings } from "../outlet/OutletSettings";
import { OutletDialog } from "../OutletDialog";
import { isNotFound, outletArchiveReasons } from "../rules";
import { Facts, Section } from "../Section";
import { outletSetup } from "../setup";
import { SetupChecklist } from "../SetupChecklist";
import type { AdminFoodOutlet } from "../types";
import { useNotice } from "../useNotice";
import { AccountName } from "./AccountName";
import { LicenceSection } from "./LicenceSection";
import { businessesPath, businessPath, menuPath } from "./paths";

type Action = "activate" | "deactivate" | "archive" | "edit";

/** One outlet for administrators: lifecycle, licence review, profile and settings. Its members alone set the delivery PIN codes. */
export function FoodOutletPage() {
  const { businessId = "", outletId = "" } = useParams();
  return <OutletDetail key={outletId} businessId={businessId} outletId={outletId} />;
}

function OutletDetail({ businessId, outletId }: { businessId: string; outletId: string }) {
  const query = useFoodOutlet(outletId);
  const business = useFoodBusiness(businessId);
  const [dialog, setDialog] = useState<{ action: Action; outlet: AdminFoodOutlet } | null>(null);
  const { notice, notify } = useNotice();
  const close: CloseDialog = (message) => {
    setDialog(null);
    notify(message);
  };

  const found = isNotFound(query.error) ? undefined : query.data;
  // A link that joins an outlet to the wrong business must not show it under that name.
  const outlet = found?.businessId === businessId ? found : undefined;
  const parents = [
    { label: "Food businesses", to: businessesPath },
    { label: business.data?.names.displayName ?? "Business", to: businessPath(businessId) },
  ];
  if (!outlet) {
    return (
      <>
        <PageBreadcrumbs parents={parents} current="Outlet" />
        {query.isPending ? (
          <TableSkeleton label="Loading the outlet" />
        ) : found || isNotFound(query.error) ? (
          <EmptyState title="Outlet not found" message="This business has no such outlet." />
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

  const { archive, licence } = outlet;
  const { businessStatus, pause, profile, status } = outlet.outlet;
  const open = (action: Action) => setDialog({ action, outlet });
  // An outlet of a rejected application is only archived; the server refuses every other change.
  const editable = archive === null && businessStatus !== "rejected";

  return (
    <>
      <PageBreadcrumbs parents={parents} current={profile.name} />
      <PageHeader
        title={profile.name}
        description={`${profile.city}, ${profile.state}`}
        actions={
          <Stack direction="row" spacing={1} useFlexGap sx={{ flexWrap: "wrap" }}>
            <Button variant="outlined" component={RouterLink} to={menuPath(businessId, outletId)}>
              Menu
            </Button>
            {archive ? null : status === "active" ? (
              <Button variant="outlined" color="error" onClick={() => open("deactivate")}>
                Deactivate
              </Button>
            ) : (
              <>
                <Button variant="contained" onClick={() => open("activate")}>
                  Activate
                </Button>
                <Button variant="outlined" color="error" onClick={() => open("archive")}>
                  Archive
                </Button>
              </>
            )}
          </Stack>
        }
      />
      <Box sx={{ mb: 2 }}>
        <OutletStatusChip status={status} archived={archive !== null} paused={pause.isPaused} />{" "}
        Business: <BusinessStatusChip status={businessStatus} />
      </Box>
      {archive ? (
        <Alert severity="info" role="note" sx={{ mb: 2 }}>
          <strong>Archived: {labelOf(archiveReasonLabels, archive.reason)}</strong>
          <Facts
            items={[
              ["Archived on", formatDateTime(archive.archivedAtUtc)],
              ["Archived by", <AccountName key="by" userId={archive.archivedByUserId} />],
              ["Internal note", archive.note],
            ]}
          />
        </Alert>
      ) : null}

      <Section title="Setup">
        <SetupChecklist steps={outletSetup(outlet.outlet, licence.verified?.expiresOn ?? null)} />
      </Section>
      <LicenceSection outlet={outlet} readOnly={!editable} notify={notify} />
      <OutletProfile
        outlet={outlet.outlet}
        actions={
          editable ? (
            <Button size="small" variant="outlined" onClick={() => open("edit")}>
              Correct profile
            </Button>
          ) : null
        }
      />
      <OutletSettings
        outlet={outlet}
        api={foodAdminApi}
        mayManage={editable}
        mayPause={editable}
        notify={notify}
      />
      {dialog ? <OutletActionDialog {...dialog} onClose={close} /> : null}
      {notice}
    </>
  );
}

function OutletActionDialog({
  action,
  outlet,
  onClose,
}: {
  action: Action;
  outlet: AdminFoodOutlet;
  onClose: CloseDialog;
}) {
  const { name } = outlet.outlet.profile;
  switch (action) {
    case "edit":
      return (
        <OutletDialog
          outlet={outlet.outlet}
          // The unchanged kind goes along; the server reads only the profile.
          run={(input) => foodAdminApi.updateOutlet(outlet, input)}
          onSaved={() => onClose("The profile was saved.")}
          onClose={onClose}
        />
      );
    case "activate":
      return (
        <ConfirmChange
          title={`Activate ${name}?`}
          submitLabel="Activate"
          run={() => foodAdminApi.activate(outlet)}
          done={`${name} is active.`}
          onClose={onClose}
        >
          The server checks the business, the licence, the services and the opening hours, and names
          what is missing.
        </ConfirmChange>
      );
    case "deactivate":
      return (
        <ConfirmChange
          title={`Deactivate ${name}?`}
          submitLabel="Deactivate"
          tone="danger"
          run={() => foodAdminApi.deactivate(outlet)}
          done={`${name} is deactivated.`}
          onClose={onClose}
        >
          The outlet takes no orders until an administrator activates it again.
        </ConfirmChange>
      );
    case "archive":
      return (
        <DecisionDialog
          title={`Archive ${name}?`}
          submitLabel="Archive"
          reasons={outletArchiveReasons}
          run={(input) => foodAdminApi.archiveOutlet(outlet, input)}
          done={`${name} was archived.`}
          onClose={onClose}
        >
          Archiving puts the outlet away for good. Its members no longer see it. All its food orders
          must have ended first.
        </DecisionDialog>
      );
  }
}
