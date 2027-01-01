import Alert from "@mui/material/Alert";
import Button from "@mui/material/Button";
import { useState } from "react";
import { Link as RouterLink, useParams } from "react-router";

import { PageBreadcrumbs } from "@/components/PageBreadcrumbs";
import { PageHeader } from "@/components/PageHeader";
import { ErrorState, TableSkeleton } from "@/components/StateViews";
import { useAuth } from "@/features/auth/authContext";
import { AccountName } from "@/features/food/admin/AccountName";
import type { CloseDialog } from "@/features/food/ChangeDialog";
import { labelOf } from "@/features/food/labels";
import { isNotFound } from "@/features/food/rules";
import { Facts, Section } from "@/features/food/Section";
import { useNotice } from "@/features/food/useNotice";
import { formatDateTime } from "@/features/shops/format";

import { AccountSection } from "./AccountSection";
import { panditAdminApi } from "./api";
import { ConfirmPanditChange } from "./ConfirmPanditChange";
import { ReasonDialog, RejectDialog, VerifyDialog } from "./DecisionDialogs";
import { usePandit, usePanditMembers } from "./hooks";
import {
  deactivationReasonLabels,
  missingLabels,
  revocationReasonLabels,
  verificationMeaning,
} from "./labels";
import { ProviderStatusChip, VerificationStatusChip } from "./PanditChips";
import { panditAvailabilityPath, panditsPath } from "./paths";
import { EditProfileDialog } from "./ProfileDialogs";
import type { AdminPandit } from "./types";
import { VerificationHistory } from "./VerificationHistory";

type Action = "edit" | "verify" | "reject" | "revoke" | "reopen" | "activate" | "deactivate";

/** One Pandit for administrators: profile, verification, status and account, each changed separately. */
export function PanditDetailPage() {
  const { panditId = "" } = useParams();
  // The dialogs and notices of one Pandit must not stay open over another one.
  return <PanditDetail key={panditId} panditId={panditId} />;
}

function PanditDetail({ panditId }: { panditId: string }) {
  const query = usePandit(panditId);
  /** The Pandit as it was when the dialog opened: its version is the one that is sent. */
  const [dialog, setDialog] = useState<{ action: Action; pandit: AdminPandit } | null>(null);
  const { notice, notify } = useNotice();
  const close: CloseDialog = (message) => {
    setDialog(null);
    notify(message);
  };

  const pandit = isNotFound(query.error) ? undefined : query.data;
  if (!pandit) {
    return (
      <>
        <PageBreadcrumbs parents={[{ label: "Pandits", to: panditsPath }]} current="Pandit" />
        {query.isPending ? (
          <TableSkeleton label="Loading the Pandit" />
        ) : (
          <ErrorState
            title={isNotFound(query.error) ? "Pandit not found" : "Could not load this Pandit"}
            error={query.error}
            onRetry={() => void query.refetch()}
          />
        )}
      </>
    );
  }

  const { profile, provider, missing } = pandit;
  const open = (action: Action) => setDialog({ action, pandit });
  const { deactivation } = provider;

  return (
    <>
      <PageBreadcrumbs
        parents={[{ label: "Pandits", to: panditsPath }]}
        current={profile.displayName}
      />
      <PageHeader
        title={profile.displayName}
        description={`${profile.city}, ${profile.state}`}
        actions={
          <Button variant="outlined" component={RouterLink} to={panditAvailabilityPath(pandit.id)}>
            Availability
          </Button>
        }
      />
      {query.isError ? (
        <Alert severity="warning" role="alert" sx={{ mb: 2 }}>
          The latest data could not be loaded. This may be out of date.
        </Alert>
      ) : null}
      <Alert severity={missing.length > 0 ? "info" : "success"} role="note" sx={{ mb: 2 }}>
        {missing.length > 0
          ? `Still missing: ${missing.map((code) => labelOf(missingLabels, code)).join(", ")}.`
          : "Verified, active and linked to an account."}
      </Alert>

      <Section
        title="Profile"
        actions={
          <Button size="small" variant="outlined" onClick={() => open("edit")}>
            Edit profile
          </Button>
        }
      >
        <Facts
          items={[
            ["Legal name", pandit.legalName],
            ["Display name", profile.displayName],
            ["Description", profile.description],
            ["Years of experience", profile.experienceYears],
            ["City", profile.city],
            ["State", profile.state],
            ["Languages", profile.languages.join(", ")],
            ["Created", formatDateTime(pandit.createdAtUtc)],
          ]}
        />
      </Section>

      <VerificationSection pandit={pandit} open={open} />

      <Section
        title="Status"
        actions={
          <>
            <ProviderStatusChip status={provider.status} />
            {provider.status === "active" ? (
              <Button
                size="small"
                variant="outlined"
                color="error"
                onClick={() => open("deactivate")}
              >
                Deactivate
              </Button>
            ) : (
              <Button
                size="small"
                variant="outlined"
                disabled={missing.some((code) => code !== "provider_inactive")}
                onClick={() => open("activate")}
              >
                Activate
              </Button>
            )}
          </>
        }
      >
        <Facts
          items={
            deactivation
              ? [
                  ["Deactivated", formatDateTime(deactivation.deactivatedAtUtc)],
                  ["By", <AccountName key="by" userId={deactivation.deactivatedByUserId} />],
                  ["Reason", labelOf(deactivationReasonLabels, deactivation.reason)],
                  ["Internal note", deactivation.note],
                ]
              : [
                  [
                    "Meaning",
                    provider.status === "active"
                      ? "Dharma works with this Pandit. Customers do not see Pandits in this version yet."
                      : "Activation needs a verified Pandit and an account that can sign in.",
                  ],
                ]
          }
        />
      </Section>

      <AccountSection pandit={pandit} notify={notify} />
      <VerificationHistory panditId={pandit.id} />

      {dialog ? <ActionDialog {...dialog} onClose={close} /> : null}
      {notice}
    </>
  );
}

function VerificationSection({
  pandit,
  open,
}: {
  pandit: AdminPandit;
  open: (action: Action) => void;
}) {
  const { user } = useAuth();
  const members = usePanditMembers(pandit.id);
  const { status, verifiedAtUtc, verifiedByUserId } = pandit.verification;
  // Whoever is or was linked does not decide. The server refuses it too.
  const isOwn = members.data?.some(({ userId }) => userId === user?.id) ?? false;
  const noAccount = pandit.missing.includes("no_active_member");
  const button = (action: Action, label: string, danger = false, disabled = false) => (
    <Button
      size="small"
      variant="outlined"
      color={danger ? "error" : "primary"}
      disabled={disabled}
      onClick={() => open(action)}
    >
      {label}
    </Button>
  );
  return (
    <Section
      title="Verification"
      actions={
        <>
          <VerificationStatusChip status={status} />
          {isOwn ? null : status === "pending" ? (
            <>
              {button("verify", "Verify", false, noAccount)}
              {button("reject", "Reject", true)}
            </>
          ) : status === "verified" ? (
            button("revoke", "Revoke verification", true)
          ) : (
            button("reopen", "Reopen")
          )}
        </>
      }
    >
      {isOwn ? (
        <Alert severity="info" role="note" sx={{ mb: 1 }}>
          Your account is or was linked to this Pandit, so another administrator decides about the
          verification.
        </Alert>
      ) : status === "pending" && noAccount ? (
        <Alert severity="info" role="note" sx={{ mb: 1 }}>
          Link an account that can sign in before you verify.
        </Alert>
      ) : null}
      <Facts
        items={[
          ...(verifiedAtUtc && verifiedByUserId
            ? ([
                ["Verified", formatDateTime(verifiedAtUtc)],
                ["By", <AccountName key="by" userId={verifiedByUserId} />],
              ] as [string, React.ReactNode][])
            : []),
          ["Meaning", verificationMeaning],
        ]}
      />
    </Section>
  );
}

function ActionDialog({
  action,
  pandit,
  onClose,
}: {
  action: Action;
  pandit: AdminPandit;
  onClose: CloseDialog;
}) {
  const name = pandit.profile.displayName;
  switch (action) {
    case "edit":
      return <EditProfileDialog pandit={pandit} onClose={onClose} />;
    case "verify":
      return <VerifyDialog pandit={pandit} onClose={onClose} />;
    case "reject":
      return <RejectDialog pandit={pandit} onClose={onClose} />;
    case "revoke":
      return (
        <ReasonDialog
          title={`Revoke the verification of ${name}?`}
          submitLabel="Revoke verification"
          reasons={revocationReasonLabels}
          run={(input) => panditAdminApi.revokeVerification(pandit, input)}
          done="The verification was revoked."
          onClose={onClose}
        >
          The Pandit is not verified any more. The status Active or Inactive does not change by
          itself.
        </ReasonDialog>
      );
    case "reopen":
      return (
        <ConfirmPanditChange
          title={`Reopen the verification of ${name}?`}
          submitLabel="Reopen"
          run={() => panditAdminApi.reopen(pandit)}
          done="The verification was reopened."
          onClose={onClose}
        >
          The Pandit awaits verification again, and all four checks have to be made anew.
        </ConfirmPanditChange>
      );
    case "activate":
      return (
        <ConfirmPanditChange
          title={`Activate ${name}?`}
          submitLabel="Activate"
          run={() => panditAdminApi.activate(pandit)}
          done="The Pandit is active."
          onClose={onClose}
        >
          The Pandit sees the status in the partner portal. Customers do not see Pandits in this
          version yet.
        </ConfirmPanditChange>
      );
    case "deactivate":
      return (
        <ReasonDialog
          title={`Deactivate ${name}?`}
          submitLabel="Deactivate"
          reasons={deactivationReasonLabels}
          run={(input) => panditAdminApi.deactivate(pandit, input)}
          done="The Pandit was deactivated."
          onClose={onClose}
        >
          The verification stays as it is. The Pandit sees the status, but not the reason.
        </ReasonDialog>
      );
  }
}
