import Alert from "@mui/material/Alert";
import Button from "@mui/material/Button";
import Checkbox from "@mui/material/Checkbox";
import Chip from "@mui/material/Chip";
import FormControlLabel from "@mui/material/FormControlLabel";
import { useState } from "react";

import { ActionMenu, type ActionMenuItem } from "@/components/ActionMenu";
import { DataTable, type DataTableColumn } from "@/components/DataTable";
import type { AdminUser } from "@/features/access-control/types";
import { AccountName } from "@/features/food/admin/AccountName";
import { ChangeDialog, type CloseDialog } from "@/features/food/ChangeDialog";
import { useAccountNames } from "@/features/food/hooks";
import { labelOf } from "@/features/food/labels";
import { isStale } from "@/features/food/rules";
import { Facts, Section } from "@/features/food/Section";
import { OwnerPicker } from "@/features/shops/OwnerPicker";

import { panditAdminApi } from "./api";
import { ConfirmPanditChange } from "./ConfirmPanditChange";
import { usePanditChange, usePanditMembers } from "./hooks";
import { verificationStatusLabels } from "./labels";
import { isPanditOutcomeUnknown } from "./rules";
import type { AdminPandit, PanditMember } from "./types";

type OpenDialog =
  | { kind: "link" }
  /** As the membership was when the dialog opened: its version is the one that is sent. */
  | { kind: "replace" | "revoke" | "restore"; member: PanditMember };

/** The one account of a Pandit, and the earlier ones. */
export function AccountSection({ pandit, notify }: { pandit: AdminPandit; notify: CloseDialog }) {
  const members = usePanditMembers(pandit.id);
  const accounts = useAccountNames();
  const [dialog, setDialog] = useState<OpenDialog | null>(null);
  const nameOf = ({ userId }: PanditMember) =>
    accounts.data?.get(userId)?.displayName ?? `account ${userId}`;
  const close: CloseDialog = (notice) => {
    setDialog(null);
    notify(notice);
  };

  const hasAccount = members.data?.some(({ status }) => status === "active") ?? false;
  const verified = pandit.verification.status === "verified";
  const isActive = pandit.provider.status === "active";
  const mayLink = members.isSuccess && !hasAccount && !verified;

  const actionsOf = (member: PanditMember): ActionMenuItem[] => {
    const item = (
      kind: "replace" | "revoke" | "restore",
      label: string,
      danger = false,
    ): ActionMenuItem => ({ label, danger, onSelect: () => setDialog({ kind, member }) });
    if (member.status !== "active") return mayLink ? [item("restore", "Restore")] : [];
    return [
      item("replace", "Replace account"),
      ...(isActive ? [] : [item("revoke", "Revoke access", true)]),
    ];
  };

  const columns: DataTableColumn<PanditMember>[] = [
    { id: "account", header: "Account", cell: (member) => <AccountName userId={member.userId} /> },
    {
      id: "membership",
      header: "Membership",
      cell: ({ status }) => (
        <Chip
          size="small"
          variant="outlined"
          color={status === "active" ? "success" : "default"}
          label={status === "active" ? "Active" : "Revoked"}
        />
      ),
    },
    {
      id: "signIn",
      header: "Sign-in",
      cell: ({ accountIsActive }) => (accountIsActive ? "Can sign in" : "Deactivated"),
    },
    {
      id: "actions",
      header: "Actions",
      align: "right",
      cell: (member) => {
        const items = actionsOf(member);
        return items.length > 0 ? (
          <ActionMenu label={`Actions for ${nameOf(member)}`} items={items} />
        ) : (
          "—"
        );
      },
    },
  ];

  return (
    <Section
      title="Account"
      flush
      actions={
        mayLink ? (
          <Button size="small" variant="outlined" onClick={() => setDialog({ kind: "link" })}>
            Link account
          </Button>
        ) : null
      }
    >
      {verified && members.isSuccess && !hasAccount ? (
        <Alert severity="warning" role="note" sx={{ mx: 2, mb: 1 }}>
          This verified Pandit has no account. Revoke the verification first; after an account is
          linked, the checks are made again.
        </Alert>
      ) : null}
      {isActive ? (
        <Alert severity="info" role="note" sx={{ mx: 2, mb: 1 }}>
          An active Pandit keeps an account. Replace it, or deactivate the Pandit before you revoke
          the access.
        </Alert>
      ) : null}
      <DataTable
        label="Accounts"
        columns={columns}
        rows={members.data}
        getRowId={(member) => member.id}
        isPending={members.isPending}
        isFetching={members.isFetching && !members.isPending}
        error={members.error}
        onRetry={() => void members.refetch()}
        emptyTitle="No account linked"
        emptyMessage="Without an account the Pandit cannot be verified or sign in."
        minWidth={560}
      />
      {dialog?.kind === "link" ? <LinkDialog pandit={pandit} onClose={close} /> : null}
      {dialog?.kind === "replace" ? (
        <ReplaceDialog pandit={pandit} member={dialog.member} onClose={close} />
      ) : null}
      {dialog?.kind === "revoke" ? (
        <ConfirmPanditChange
          title={`Revoke the access of ${nameOf(dialog.member)}?`}
          submitLabel="Revoke access"
          tone="danger"
          run={() => panditAdminApi.revokeMember(pandit.id, dialog.member)}
          done="The access was revoked."
          onClose={close}
        >
          The account loses access to this profile at once.
          {verified
            ? " The Pandit stays verified, but no other account can be linked until the verification is revoked. To change the account, replace it instead."
            : ""}
        </ConfirmPanditChange>
      ) : null}
      {dialog?.kind === "restore" ? (
        <ConfirmPanditChange
          title={`Restore the access of ${nameOf(dialog.member)}?`}
          submitLabel="Restore"
          run={() => panditAdminApi.restoreMember(pandit.id, dialog.member)}
          done="The access was restored."
          onClose={close}
        >
          The account can open this profile again.
        </ConfirmPanditChange>
      ) : null}
    </Section>
  );
}

/**
 * A refusal is about the account that was sent, so it goes when another one is chosen. After somebody
 * else's change or without an answer it stays: that is not about the account.
 */
function forgetRefusal({ error, reset }: { error: unknown; reset: () => void }) {
  if (error && !isStale(error) && !isPanditOutcomeUnknown(error)) reset();
}

function LinkDialog({ pandit, onClose }: { pandit: AdminPandit; onClose: CloseDialog }) {
  const change = usePanditChange((userId: string) => panditAdminApi.linkAccount(pandit.id, userId));
  const [user, setUser] = useState<AdminUser | null>(null);
  const [missing, setMissing] = useState(false);
  return (
    <ChangeDialog
      title="Link account"
      submitLabel="Link account"
      change={change}
      onSubmit={(event) => {
        event.preventDefault();
        setMissing(!user);
        if (user) change.mutate(user.id, { onSuccess: () => onClose("The account was linked.") });
      }}
      onClose={onClose}
    >
      <Alert severity="info" role="note">
        The account must belong to this Pandit. An administrator who is linked cannot decide about
        this verification, also not later.
      </Alert>
      <OwnerPicker
        anyAccount
        label="Account"
        value={user}
        onChange={(next) => {
          setUser(next);
          setMissing(false);
          forgetRefusal(change);
        }}
        error={missing ? "Choose an account." : undefined}
      />
    </ChangeDialog>
  );
}

function ReplaceDialog({
  pandit,
  member,
  onClose,
}: {
  pandit: AdminPandit;
  member: PanditMember;
  onClose: CloseDialog;
}) {
  const change = usePanditChange((userId: string) =>
    panditAdminApi.replaceAccount(pandit.id, member, userId),
  );
  const [user, setUser] = useState<AdminUser | null>(null);
  const [confirmed, setConfirmed] = useState(false);
  return (
    <ChangeDialog
      title={`Replace the account of ${pandit.profile.displayName}`}
      submitLabel="Replace account"
      tone="danger"
      change={change}
      submitDisabled={!user || !confirmed}
      onSubmit={(event) => {
        event.preventDefault();
        if (!user || !confirmed) return;
        change.mutate(user.id, { onSuccess: () => onClose("The account was replaced.") });
      }}
      onClose={onClose}
    >
      <Facts items={[["Current account", <AccountName key="current" userId={member.userId} />]]} />
      <OwnerPicker
        anyAccount
        label="New account"
        value={user}
        onChange={(next) => {
          setUser(next);
          // The confirmation is about one account.
          setConfirmed(false);
          forgetRefusal(change);
        }}
        excludedUserId={member.userId}
        excludedReason="is the current account"
      />
      <Alert severity="warning" role="note">
        The membership of the current account is revoked, and it loses access at once.
      </Alert>
      <Alert severity="info" role="note">
        The verification does not change: it stays “
        {labelOf(verificationStatusLabels, pandit.verification.status)}”. Use this only when the
        same person gets another account. For another person, revoke the verification first.
      </Alert>
      <FormControlLabel
        control={
          <Checkbox
            checked={confirmed}
            disabled={!user}
            onChange={(_, checked) => setConfirmed(checked)}
          />
        }
        label="The new account belongs to the same Pandit."
      />
    </ChangeDialog>
  );
}
