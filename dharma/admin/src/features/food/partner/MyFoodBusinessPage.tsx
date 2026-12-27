import Alert from "@mui/material/Alert";
import Button from "@mui/material/Button";
import Link from "@mui/material/Link";
import Typography from "@mui/material/Typography";
import { useState } from "react";
import { Link as RouterLink } from "react-router";

import { PageHeader } from "@/components/PageHeader";
import { ErrorState, TableSkeleton } from "@/components/StateViews";
import { formatDate } from "@/features/shops/format";

import { foodPartnerApi } from "../api";
import { ApplicationDialog, type PreviousApplication } from "../ApplicationDialog";
import { BusinessStatusChip } from "../FoodChips";
import { useOwnFoodOutlets } from "../hooks";
import { labelOf, memberRoleLabels, rejectionReasonLabels } from "../labels";
import { Facts, Section } from "../Section";
import { SetupChecklist } from "../SetupChecklist";
import type { FoodBusinessStatus, FoodOutletListItem, PartnerFoodBusiness } from "../types";
import { useNotice } from "../useNotice";
import { PartnerBusinessGate } from "./PartnerBusinessGate";
import { ownOutletsPath } from "./paths";
import { useSelectedBusiness } from "./useSelectedBusiness";

/** The start page of a food partner: one of their businesses at a glance. */
export function MyFoodBusinessPage() {
  const selection = useSelectedBusiness();
  const [application, setApplication] = useState<{ previous?: PreviousApplication } | null>(null);
  const { notice, notify } = useNotice();
  const isOwner = selection.businesses.data?.some(({ role }) => role === "owner") ?? false;

  return (
    <>
      <PageHeader
        title="My business"
        actions={
          isOwner ? (
            <Button variant="outlined" onClick={() => setApplication({})}>
              Apply for another business
            </Button>
          ) : null
        }
      />
      <PartnerBusinessGate selection={selection}>
        {(business) => (
          <Overview
            key={business.id}
            business={business}
            onApplyAgain={(previous) => setApplication({ previous })}
          />
        )}
      </PartnerBusinessGate>
      {application ? (
        <ApplicationDialog
          chooseOwner={false}
          previous={application.previous}
          run={(input) => foodPartnerApi.apply(input)}
          onCreated={(id) => {
            setApplication(null);
            notify("The application was sent. A Dharma administrator reviews it.");
            selection.select(id);
          }}
          onClose={() => setApplication(null)}
        />
      ) : null}
      {notice}
    </>
  );
}

const statusTexts: Record<FoodBusinessStatus, string | null> = {
  pending_approval:
    "A Dharma administrator reviews the application. Outlets take no orders until it is approved.",
  approved: null,
  suspended: "The business is suspended. None of its outlets takes orders. Contact Dharma support.",
  rejected: null,
};

function Overview({
  business,
  onApplyAgain,
}: {
  business: PartnerFoodBusiness;
  onApplyAgain: (previous: PreviousApplication) => void;
}) {
  const outlets = useOwnFoodOutlets(business.id);
  const { contact, rejection, role, status } = business;
  const statusText = statusTexts[status];
  return (
    <>
      {statusText ? (
        <Alert severity={status === "suspended" ? "error" : "info"} role="note" sx={{ mb: 2 }}>
          {statusText}
        </Alert>
      ) : null}
      {rejection ? (
        <Alert
          severity="error"
          role="note"
          sx={{ mb: 2 }}
          action={
            role === "owner" && contact ? (
              <Button
                color="inherit"
                size="small"
                onClick={() => onApplyAgain({ ...business, contact })}
              >
                Apply again
              </Button>
            ) : undefined
          }
        >
          The application was rejected on {formatDate(rejection.rejectedAtUtc)}:{" "}
          {labelOf(rejectionReasonLabels, rejection.reason)}.
        </Alert>
      ) : null}

      <Section title={business.displayName} actions={<BusinessStatusChip status={status} />}>
        <Facts
          items={[
            ["Legal name", business.legalName],
            ["Your role", labelOf(memberRoleLabels, role)],
            ...(contact
              ? ([
                  ["Contact phone", contact.contactPhone],
                  ["Contact email", contact.contactEmail],
                  ["GSTIN", contact.gstin],
                ] as [string, string | null][])
              : []),
          ]}
        />
      </Section>

      <Section
        title="Outlets and setup"
        actions={
          <Link component={RouterLink} to={ownOutletsPath(business.id)}>
            {role === "owner" ? "All outlets" : "Your outlets"}
          </Link>
        }
      >
        {outlets.isPending ? (
          <TableSkeleton label="Loading outlets" rows={3} />
        ) : outlets.isError ? (
          <ErrorState error={outlets.error} onRetry={() => void outlets.refetch()} />
        ) : (
          <OutletSummary business={business} outlets={outlets.data} />
        )}
      </Section>
    </>
  );
}

function OutletSummary({
  business,
  outlets,
}: {
  business: PartnerFoodBusiness;
  outlets: FoodOutletListItem[];
}) {
  const count = (matches: (outlet: FoodOutletListItem) => boolean) =>
    outlets.filter(matches).length;
  if (outlets.length === 0) {
    return (
      <Typography color="text.secondary">
        {business.role === "owner"
          ? "No outlet yet. Create the first one under My outlets."
          : "No outlet is assigned to you. Ask Dharma support to assign one."}
      </Typography>
    );
  }
  const all = outlets.length;
  const licensed = count(({ licenceExpiresOn }) => licenceExpiresOn !== null);
  const inReview = count(({ licenceInReview }) => licenceInReview);
  const active = count(({ status }) => status === "active");
  const paused = count(({ isPaused }) => isPaused);
  return (
    <SetupChecklist
      steps={[
        { label: "Business approved", done: business.status === "approved" },
        {
          label: "FSSAI licences verified",
          done: licensed === all,
          detail: `${licensed} of ${all} outlets${inReview ? `, ${inReview} in review` : ""}`,
        },
        {
          label: "Outlets activated",
          done: active === all,
          detail: `${active} of ${all} outlets${paused ? `, ${paused} paused now` : ""}`,
        },
      ]}
    />
  );
}
