import Alert from "@mui/material/Alert";
import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import Link from "@mui/material/Link";
import Stack from "@mui/material/Stack";
import { type ReactNode, useState } from "react";
import { Link as RouterLink, useNavigate, useParams } from "react-router";

import { PageBreadcrumbs } from "@/components/PageBreadcrumbs";
import { PageHeader } from "@/components/PageHeader";
import { ErrorState, TableSkeleton } from "@/components/StateViews";
import { formatDateTime } from "@/features/shops/format";

import { foodAdminApi } from "../api";
import { ApplicationDialog } from "../ApplicationDialog";
import { type CloseDialog, ConfirmChange } from "../ChangeDialog";
import { DecisionDialog } from "../DecisionDialog";
import { BusinessStatusChip } from "../FoodChips";
import { useFoodBusiness, useFoodOutlets } from "../hooks";
import { archiveReasonLabels, labelOf, rejectionReasonLabels } from "../labels";
import { OutletDialog } from "../OutletDialog";
import { OutletTable } from "../OutletTable";
import { businessArchiveReasons, isNotFound, rejectionReasons } from "../rules";
import { Facts, Section } from "../Section";
import type { AdminFoodBusiness, FoodBusinessStatus } from "../types";
import { useNotice } from "../useNotice";
import { AccountName } from "./AccountName";
import { ContactDialog, NamesDialog } from "./BusinessEditDialogs";
import { MembersSection } from "./MembersSection";
import { businessesPath, businessPath, foodOrdersPath, outletPath } from "./paths";

type Action =
  | "approve"
  | "reject"
  | "suspend"
  | "reinstate"
  | "archive"
  | "apply-again"
  | "names"
  | "contact"
  | "outlet";

/** The business as it was when the dialog opened: its version is the one that is sent. */
interface OpenDialog {
  action: Action;
  business: AdminFoodBusiness;
}

const decisions: Record<FoodBusinessStatus, { action: Action; label: string; danger?: boolean }[]> =
  {
    pending_approval: [
      { action: "approve", label: "Approve" },
      { action: "reject", label: "Reject", danger: true },
      { action: "archive", label: "Archive", danger: true },
    ],
    approved: [{ action: "suspend", label: "Suspend", danger: true }],
    suspended: [
      { action: "reinstate", label: "Reinstate" },
      { action: "archive", label: "Archive", danger: true },
    ],
    rejected: [{ action: "archive", label: "Archive", danger: true }],
  };

/** One food business for administrators: decisions, corrections, members and outlets. */
export function FoodBusinessDetailPage() {
  const { businessId = "" } = useParams();
  // The dialogs and notices of one business must not stay open over another one.
  return <BusinessDetail key={businessId} businessId={businessId} />;
}

function BusinessDetail({ businessId }: { businessId: string }) {
  const query = useFoodBusiness(businessId);
  const [dialog, setDialog] = useState<OpenDialog | null>(null);
  const { notice, notify } = useNotice();
  const close: CloseDialog = (message) => {
    setDialog(null);
    notify(message);
  };

  const business = isNotFound(query.error) ? undefined : query.data;
  if (!business) {
    return (
      <>
        <PageBreadcrumbs
          parents={[{ label: "Food businesses", to: businessesPath }]}
          current="Business"
        />
        {query.isPending ? (
          <TableSkeleton label="Loading the business" />
        ) : (
          <ErrorState
            title={isNotFound(query.error) ? "Business not found" : "Could not load this business"}
            error={query.error}
            onRetry={() => void query.refetch()}
          />
        )}
      </>
    );
  }

  const { archive, contact, names, rejection, status } = business;
  const editable = archive === null && status !== "rejected";
  const open = (action: Action) => setDialog({ action, business });
  const button = (action: Action, label: string) => (
    <Button size="small" variant="outlined" onClick={() => open(action)}>
      {label}
    </Button>
  );

  return (
    <>
      <PageBreadcrumbs
        parents={[{ label: "Food businesses", to: businessesPath }]}
        current={names.displayName}
      />
      <PageHeader
        title={names.displayName}
        description={names.legalName}
        actions={
          archive ? null : (
            <Stack direction="row" spacing={1} useFlexGap sx={{ flexWrap: "wrap" }}>
              {status === "rejected" ? button("apply-again", "New application") : null}
              {decisions[status]?.map(({ action, label, danger }) => (
                <Button
                  key={action}
                  variant={danger ? "outlined" : "contained"}
                  color={danger ? "error" : "primary"}
                  onClick={() => open(action)}
                >
                  {label}
                </Button>
              ))}
            </Stack>
          )
        }
      />
      <Box sx={{ mb: 2 }}>
        <BusinessStatusChip status={status} archived={archive !== null} />
        <Button
          size="small"
          component={RouterLink}
          to={`${foodOrdersPath}?businessId=${encodeURIComponent(business.id)}`}
          sx={{ ml: 1 }}
        >
          Orders
        </Button>
      </Box>

      {rejection ? (
        <Alert severity="error" role="note" sx={{ mb: 2 }}>
          <strong>Rejected: {labelOf(rejectionReasonLabels, rejection.reason)}</strong>
          <Facts
            items={[
              ["Rejected on", formatDateTime(rejection.rejectedAtUtc)],
              ["Rejected by", <AccountName key="by" userId={rejection.rejectedByUserId} />],
              ["Internal note", rejection.note],
            ]}
          />
        </Alert>
      ) : null}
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

      <Section
        title="Profile"
        actions={
          editable ? (
            <>
              {button("names", "Correct names")}
              {button("contact", "Correct contact")}
            </>
          ) : null
        }
      >
        <Facts
          items={[
            ["Legal name", names.legalName],
            ["Display name", names.displayName],
            ["Contact phone", contact.contactPhone],
            ["Contact email", contact.contactEmail],
            ["GSTIN", contact.gstin],
            [
              "Earlier application",
              business.previousBusinessId ? (
                <Link component={RouterLink} to={businessPath(business.previousBusinessId)}>
                  Rejected application
                </Link>
              ) : null,
            ],
          ]}
        />
      </Section>

      <MembersSection businessId={businessId} readOnly={archive !== null} notify={notify} />
      <OutletsSection
        businessId={businessId}
        action={editable ? button("outlet", "New outlet") : null}
      />

      {dialog ? <BusinessDialog dialog={dialog} onClose={close} /> : null}
      {notice}
    </>
  );
}

function OutletsSection({ businessId, action }: { businessId: string; action: ReactNode }) {
  const outlets = useFoodOutlets(businessId);
  return (
    <Section title="Outlets" flush actions={action}>
      <OutletTable
        outlets={outlets}
        pathOf={(outlet) => outletPath(businessId, outlet.id)}
        emptyMessage="This business has no outlet yet."
      />
    </Section>
  );
}

function BusinessDialog({
  dialog: { action, business },
  onClose,
}: {
  dialog: OpenDialog;
  onClose: CloseDialog;
}) {
  const navigate = useNavigate();
  const name = business.names.displayName;
  switch (action) {
    case "names":
      return <NamesDialog business={business} onClose={onClose} />;
    case "contact":
      return <ContactDialog business={business} onClose={onClose} />;
    case "outlet":
      return (
        <OutletDialog
          run={(input) => foodAdminApi.createOutlet(business.id, input)}
          onSaved={(id) => void navigate(outletPath(business.id, id))}
          onClose={onClose}
        />
      );
    case "apply-again":
      return (
        <ApplicationDialog
          chooseOwner
          previous={{ ...business.names, id: business.id, contact: business.contact }}
          run={(input, ownerUserId) =>
            foodAdminApi.createBusiness({ ...input, ownerUserId: ownerUserId! })
          }
          onCreated={(id) => void navigate(businessPath(id))}
          onClose={onClose}
        />
      );
    case "approve":
      return (
        <ConfirmChange
          title={`Approve ${name}?`}
          submitLabel="Approve"
          run={() => foodAdminApi.approve(business)}
          done={`${name} is approved.`}
          onClose={onClose}
        >
          The outlets of the business can then be activated one by one.
        </ConfirmChange>
      );
    case "suspend":
      return (
        <ConfirmChange
          title={`Suspend ${name}?`}
          submitLabel="Suspend"
          tone="danger"
          run={() => foodAdminApi.suspend(business)}
          done={`${name} is suspended.`}
          onClose={onClose}
        >
          None of its outlets takes orders until the business is reinstated.
        </ConfirmChange>
      );
    case "reinstate":
      return (
        <ConfirmChange
          title={`Reinstate ${name}?`}
          submitLabel="Reinstate"
          run={() => foodAdminApi.reinstate(business)}
          done={`${name} is approved again.`}
          onClose={onClose}
        >
          Its active outlets can take orders again when nothing else prevents them.
        </ConfirmChange>
      );
    case "reject":
      return (
        <DecisionDialog
          title={`Reject ${name}?`}
          submitLabel="Reject"
          reasons={rejectionReasons}
          run={(input) => foodAdminApi.reject(business, input)}
          done={`${name} was rejected.`}
          onClose={onClose}
        >
          A rejection is final. The applicant sees the reason and can apply again with a new
          application.
        </DecisionDialog>
      );
    case "archive":
      return (
        <DecisionDialog
          title={`Archive ${name}?`}
          submitLabel="Archive"
          reasons={businessArchiveReasons(business.status)}
          run={(input) => foodAdminApi.archiveBusiness(business, input)}
          done={`${name} was archived.`}
          onClose={onClose}
        >
          Archiving puts the business away for good. It is no decision on an application: to refuse
          one, reject it. All outlets must be archived and all food orders must have ended first.
        </DecisionDialog>
      );
  }
}
