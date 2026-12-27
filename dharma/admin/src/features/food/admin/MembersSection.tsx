import Button from "@mui/material/Button";
import Chip from "@mui/material/Chip";
import { useState } from "react";

import { ActionMenu, type ActionMenuItem } from "@/components/ActionMenu";
import { DataTable, type DataTableColumn } from "@/components/DataTable";

import type { CloseDialog } from "../ChangeDialog";
import { useAccountNames, useFoodMembers, useFoodOutlets } from "../hooks";
import { labelOf, memberRoleLabels } from "../labels";
import { Section } from "../Section";
import type { FoodMember } from "../types";
import { AccountName } from "./AccountName";
import { MemberDialog, type OpenMemberDialog } from "./MemberDialogs";

/** Who works in this business. Only administrators add, change or revoke memberships. */
export function MembersSection({
  businessId,
  readOnly,
  notify,
}: {
  businessId: string;
  readOnly: boolean;
  notify: CloseDialog;
}) {
  const members = useFoodMembers(businessId);
  const outlets = useFoodOutlets(businessId);
  const accounts = useAccountNames();
  const [dialog, setDialog] = useState<OpenMemberDialog | null>(null);
  const openDialog = (next: OpenMemberDialog) => {
    // Owners create outlets too, so the choice in the dialog must not come from an older list.
    if (next.kind === "add" || next.kind === "outlets") void outlets.refetch();
    setDialog(next);
  };
  const nameOf = (member: FoodMember) =>
    accounts.data?.get(member.userId)?.displayName ?? `account ${member.userId}`;

  const describeOutlets = (member: FoodMember) => {
    if (!member.isActive) return "—";
    if (member.role === "owner") return "All outlets";
    if (member.outletIds.length === 0) return "None";
    return member.outletIds
      .map((id) => outlets.data?.find((outlet) => outlet.id === id)?.name ?? "Unnamed outlet")
      .join(", ");
  };

  const actionsOf = (member: FoodMember): ActionMenuItem[] => {
    const open = (kind: Exclude<OpenMemberDialog["kind"], "add">) => () =>
      openDialog({ kind, member, name: nameOf(member) });
    if (!member.isActive) return [{ label: "Restore", onSelect: open("restore") }];
    return [
      { label: "Change role", onSelect: open("role") },
      member.role === "owner"
        ? { label: "Transfer ownership", onSelect: open("transfer") }
        : { label: "Assign outlets", onSelect: open("outlets") },
      { label: "Revoke access", danger: true, onSelect: open("revoke") },
    ];
  };

  const columns: DataTableColumn<FoodMember>[] = [
    { id: "member", header: "Member", cell: (member) => <AccountName userId={member.userId} /> },
    { id: "role", header: "Role", cell: (member) => labelOf(memberRoleLabels, member.role) },
    {
      id: "membership",
      header: "Membership",
      cell: (member) => (
        <Chip
          size="small"
          variant="outlined"
          color={member.isActive ? "success" : "default"}
          label={member.isActive ? "Active" : "Revoked"}
        />
      ),
    },
    {
      id: "account",
      header: "Account",
      cell: (member) => (member.accountIsActive ? "Can sign in" : "Deactivated"),
    },
    { id: "outlets", header: "Outlets", cell: describeOutlets },
    ...(readOnly
      ? []
      : [
          {
            id: "actions",
            header: "Actions",
            align: "right" as const,
            cell: (member: FoodMember) => (
              <ActionMenu label={`Actions for ${nameOf(member)}`} items={actionsOf(member)} />
            ),
          },
        ]),
  ];

  return (
    <Section
      title="Members"
      flush
      actions={
        readOnly ? null : (
          <Button size="small" variant="outlined" onClick={() => openDialog({ kind: "add" })}>
            Add member
          </Button>
        )
      }
    >
      <DataTable
        label="Members"
        columns={columns}
        rows={members.data}
        getRowId={(member) => member.id}
        isPending={members.isPending}
        isFetching={members.isFetching && !members.isPending}
        error={members.error}
        onRetry={() => void members.refetch()}
        emptyTitle="No members"
        emptyMessage="Add an owner first."
        minWidth={720}
      />
      {dialog ? (
        <MemberDialog
          dialog={dialog}
          businessId={businessId}
          members={members.data ?? []}
          outlets={outlets.data ?? []}
          nameOf={nameOf}
          onClose={(notice) => {
            setDialog(null);
            notify(notice);
          }}
        />
      ) : null}
    </Section>
  );
}
