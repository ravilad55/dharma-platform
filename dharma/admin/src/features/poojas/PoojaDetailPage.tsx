import Alert from "@mui/material/Alert";
import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import Typography from "@mui/material/Typography";
import { type ReactNode, useState } from "react";
import { Link as RouterLink, useParams } from "react-router";

import { PageBreadcrumbs } from "@/components/PageBreadcrumbs";
import { PageHeader } from "@/components/PageHeader";
import { ErrorState, TableSkeleton } from "@/components/StateViews";
import { AccountName } from "@/features/food/admin/AccountName";
import type { CloseDialog } from "@/features/food/ChangeDialog";
import { labelOf } from "@/features/food/labels";
import { isNotFound } from "@/features/food/rules";
import { Facts, Section } from "@/features/food/Section";
import { useNotice } from "@/features/food/useNotice";
import { formatDateTime } from "@/features/shops/format";

import { poojaApi } from "./api";
import { useIsContentApprover, usePooja, usePoojaHistory, usePoojaRevisions } from "./hooks";
import { stepLabels } from "./labels";
import { editPoojaPath, poojasPath } from "./paths";
import { PublicationChip, RevisionChip } from "./PoojaChips";
import { RevisionContent } from "./RevisionContent";
import { changedParts } from "./rules";
import { StepDialog } from "./StepDialog";
import type { AdminPooja, PoojaRevision } from "./types";

type Action =
  | "start"
  | "submit"
  | "withdraw"
  | "approve"
  | "reject"
  | "publish"
  | "republish"
  | "unpublish"
  | "archive";

/** One Pooja: the version that is being worked on, the released one, and everything that happened. */
export function PoojaDetailPage() {
  const { poojaId = "" } = useParams();
  // The dialogs and notices of one Pooja must not stay open over another one.
  return <PoojaDetail key={poojaId} poojaId={poojaId} />;
}

function PoojaDetail({ poojaId }: { poojaId: string }) {
  const query = usePooja(poojaId);
  /** The Pooja as it was when the dialog opened: its version is the one that is sent. */
  const [dialog, setDialog] = useState<{ action: Action; pooja: AdminPooja } | null>(null);
  const { notice, notify } = useNotice();
  const approver = useIsContentApprover();
  const close: CloseDialog = (message) => {
    setDialog(null);
    notify(message);
  };

  const pooja = isNotFound(query.error) ? undefined : query.data;
  const shown = pooja && (pooja.working ?? pooja.live);
  if (!pooja || !shown) {
    return (
      <>
        <PageBreadcrumbs parents={[{ label: "Poojas", to: poojasPath }]} current="Pooja" />
        {query.isPending ? (
          <TableSkeleton label="Loading the Pooja" />
        ) : (
          <ErrorState
            title={isNotFound(query.error) ? "Pooja not found" : "Could not load this Pooja"}
            error={query.error}
            onRetry={() => void query.refetch()}
          />
        )}
      </>
    );
  }

  const { live, working, publication } = pooja;
  const button = (action: Action, label: string, danger = false) => (
    <Button
      size="small"
      variant="outlined"
      color={danger ? "error" : "primary"}
      onClick={() => setDialog({ action, pooja })}
    >
      {label}
    </Button>
  );
  const archived = publication === "archived";

  return (
    <>
      <PageBreadcrumbs parents={[{ label: "Poojas", to: poojasPath }]} current={shown.name} />
      <PageHeader
        title={shown.name}
        actions={
          <Box sx={{ display: "flex", gap: 1, alignItems: "center", flexWrap: "wrap" }}>
            <PublicationChip publication={publication} />
            {approver && !archived && publication !== "published"
              ? button("archive", "Archive", true)
              : null}
          </Box>
        }
      />
      {query.isError ? (
        <Alert severity="warning" role="alert" sx={{ mb: 2 }}>
          The latest data could not be loaded. This may be out of date.
        </Alert>
      ) : null}
      {approver || archived ? null : (
        <Alert severity="info" role="note" sx={{ mb: 2 }}>
          You can write and submit versions. Approving, rejecting and publishing needs the role
          Content approver.
        </Alert>
      )}

      {working ? (
        <Section
          title={`Version ${working.number}, not visible to customers`}
          actions={
            <>
              <RevisionChip status={working.status} />
              {archived ? null : (
                <>
                  {working.status === "draft" || working.status === "rejected" ? (
                    <Button
                      size="small"
                      variant="outlined"
                      component={RouterLink}
                      to={editPoojaPath(pooja.id)}
                    >
                      Edit
                    </Button>
                  ) : (
                    button("withdraw", "Withdraw to draft")
                  )}
                  {working.status === "draft" ? button("submit", "Submit for approval") : null}
                  {approver && working.status === "pending_approval" ? (
                    <>
                      {button("approve", "Approve")}
                      {button("reject", "Reject", true)}
                    </>
                  ) : null}
                  {approver && working.status === "approved" ? button("publish", "Publish") : null}
                </>
              )}
            </>
          }
        >
          <WorkingNotes pooja={pooja} working={working} />
          <RevisionContent revision={working} />
        </Section>
      ) : null}

      {live ? (
        <Section
          title={
            publication === "published"
              ? `Version ${live.number}, visible to customers`
              : `Version ${live.number}, no longer visible to customers`
          }
          actions={
            archived ? undefined : (
              <>
                {working ? null : button("start", "Start a new version")}
                {approver && publication === "unpublished"
                  ? button("republish", "Publish again")
                  : null}
                {approver && publication === "published"
                  ? button("unpublish", "Unpublish", true)
                  : null}
              </>
            )
          }
        >
          <RevisionContent revision={live} />
        </Section>
      ) : null}

      <Revisions poojaId={pooja.id} />
      <History poojaId={pooja.id} />

      {dialog ? <ActionDialog {...dialog} onClose={close} /> : null}
      {notice}
    </>
  );
}

/** Why the last version was sent back, and what differs from what customers see. */
function WorkingNotes({ pooja, working }: { pooja: AdminPooja; working: PoojaRevision }) {
  const history = usePoojaHistory(pooja.id).data;
  const refusal =
    working.status === "rejected"
      ? history?.findLast(
          ({ step, revisionNumber }) => step === "rejected" && revisionNumber === working.number,
        )
      : undefined;
  const changes = pooja.live ? changedParts(pooja.live, working) : [];
  return (
    <>
      {refusal ? (
        <Alert severity="error" role="note" sx={{ mb: 2, whiteSpace: "pre-line" }}>
          Rejected: {refusal.note}
        </Alert>
      ) : null}
      {pooja.live ? (
        <Alert severity="info" role="note" sx={{ mb: 2 }}>
          {changes.length > 0
            ? `Differs from version ${pooja.live.number} in: ${changes.join(", ")}.`
            : `The content is the same as in version ${pooja.live.number}.`}
        </Alert>
      ) : null}
    </>
  );
}

function Revisions({ poojaId }: { poojaId: string }) {
  const revisions = usePoojaRevisions(poojaId);
  const [open, setOpen] = useState<number | null>(null);
  return (
    <Section title="Versions">
      <Loaded query={revisions} label="Loading the versions">
        {(list) => (
          <Box component="ol" sx={{ m: 0, p: 0, listStyle: "none" }}>
            {list.toReversed().map((revision) => {
              const expanded = open === revision.number;
              return (
                <Box component="li" key={revision.id} sx={{ mb: 1 }}>
                  <Box sx={{ display: "flex", gap: 1, alignItems: "center", flexWrap: "wrap" }}>
                    <Typography sx={{ fontWeight: 600 }}>Version {revision.number}</Typography>
                    <RevisionChip status={revision.status} />
                    <Typography variant="body2" color="text.secondary">
                      {formatDateTime(revision.updatedAtUtc)}
                    </Typography>
                    <Button
                      size="small"
                      aria-expanded={expanded}
                      aria-label={`${expanded ? "Hide" : "Show"} version ${revision.number}`}
                      onClick={() => setOpen(expanded ? null : revision.number)}
                    >
                      {expanded ? "Hide" : "Show"}
                    </Button>
                  </Box>
                  {expanded ? <RevisionContent revision={revision} /> : null}
                </Box>
              );
            })}
          </Box>
        )}
      </Loaded>
    </Section>
  );
}

function History({ poojaId }: { poojaId: string }) {
  const history = usePoojaHistory(poojaId);
  return (
    <Section title="History">
      <Loaded query={history} label="Loading the history">
        {(steps) => (
          <Box component="ol" reversed sx={{ m: 0, pl: 3 }}>
            {steps.toReversed().map((entry, index) => (
              <Box component="li" key={steps.length - index} sx={{ mb: 2 }}>
                <Typography sx={{ fontWeight: 600 }}>{labelOf(stepLabels, entry.step)}</Typography>
                <Facts
                  items={[
                    ["Version", entry.revisionNumber],
                    ["When", formatDateTime(entry.atUtc)],
                    ["Administrator", <AccountName key="by" userId={entry.byUserId} />],
                    ...(entry.note ? ([["Internal note", entry.note]] as [string, string][]) : []),
                  ]}
                />
              </Box>
            ))}
          </Box>
        )}
      </Loaded>
    </Section>
  );
}

function Loaded<T>({
  query,
  label,
  children,
}: {
  query: { data: T | undefined; error: unknown; isError: boolean; refetch: () => unknown };
  label: string;
  children: (data: T) => ReactNode;
}) {
  if (query.isError) return <ErrorState error={query.error} onRetry={() => void query.refetch()} />;
  if (query.data === undefined) return <TableSkeleton label={label} rows={3} />;
  return children(query.data);
}

function ActionDialog({
  action,
  pooja,
  onClose,
}: {
  action: Action;
  pooja: AdminPooja;
  onClose: CloseDialog;
}) {
  const { live, working } = pooja;
  const name = (working ?? live)!.name;
  const version = `version ${(action === "republish" ? live : (working ?? live))!.number}`;
  switch (action) {
    case "start":
      return (
        <StepDialog
          title={`Start a new version of ${name}?`}
          submitLabel="Start version"
          run={() => poojaApi.startRevision(pooja)}
          done="A new draft was started."
          onClose={onClose}
        >
          The draft is a copy of version {live!.number}. What customers see does not change until
          the new version is approved and published.
        </StepDialog>
      );
    case "submit":
      return (
        <StepDialog
          title={`Submit ${version} for approval?`}
          submitLabel="Submit"
          run={() => poojaApi.submit(pooja)}
          done="The version was submitted."
          onClose={onClose}
        >
          A content approver decides about it. It cannot be edited until then, unless you withdraw
          it.
        </StepDialog>
      );
    case "withdraw":
      return (
        <StepDialog
          title={`Withdraw ${version} to a draft?`}
          submitLabel="Withdraw"
          run={() => poojaApi.withdraw(pooja)}
          done="The version is a draft again."
          onClose={onClose}
        >
          {working?.status === "approved"
            ? "The approval is lost. The version has to be submitted and approved again."
            : "The version can be edited again, and has to be submitted again."}
        </StepDialog>
      );
    case "approve":
      return (
        <StepDialog
          title={`Approve ${version} of ${name}?`}
          submitLabel="Approve"
          run={() => poojaApi.approve(pooja)}
          done="The version was approved."
          onClose={onClose}
        >
          You confirm the content, the price and the samagri checklist as shown in the preview.
          Customers see it only after it is published.
        </StepDialog>
      );
    case "reject":
      return (
        <StepDialog
          title={`Reject ${version} of ${name}?`}
          submitLabel="Reject"
          tone="danger"
          note="required"
          run={(note) => poojaApi.reject(pooja, note)}
          done="The version was rejected."
          onClose={onClose}
        >
          It can be edited and submitted again. What customers see now does not change.
        </StepDialog>
      );
    case "publish":
      return (
        <StepDialog
          title={`Publish ${version} of ${name}?`}
          submitLabel="Publish"
          run={() => poojaApi.publish(pooja, working!.number)}
          done="The version is published."
          onClose={onClose}
        >
          {live ? `It replaces version ${live.number} for customers. ` : ""}A published version can
          never be changed again; a change needs a new version.
        </StepDialog>
      );
    case "republish":
      return (
        <StepDialog
          title={`Publish ${version} of ${name} again?`}
          submitLabel="Publish again"
          run={() => poojaApi.publish(pooja, live!.number)}
          done="The version is published again."
          onClose={onClose}
        >
          Exactly the approved content of this version becomes visible again.
        </StepDialog>
      );
    case "unpublish":
      return (
        <StepDialog
          title={`Unpublish ${name}?`}
          submitLabel="Unpublish"
          tone="danger"
          note="optional"
          run={(note) => poojaApi.unpublish(pooja, note)}
          done="The Pooja was unpublished."
          onClose={onClose}
        >
          Customers stop seeing it at once. It can be published again.
        </StepDialog>
      );
    case "archive":
      return (
        <StepDialog
          title={`Archive ${name}?`}
          submitLabel="Archive"
          tone="danger"
          note="optional"
          run={(note) => poojaApi.archive(pooja, note)}
          done="The Pooja was archived."
          onClose={onClose}
        >
          This is final: an archived Pooja can never be changed or published again. Nothing is
          deleted.
        </StepDialog>
      );
  }
}
