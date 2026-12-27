import Alert from "@mui/material/Alert";
import Checkbox from "@mui/material/Checkbox";
import FormControlLabel from "@mui/material/FormControlLabel";
import FormGroup from "@mui/material/FormGroup";
import MenuItem from "@mui/material/MenuItem";
import TextField from "@mui/material/TextField";
import Typography from "@mui/material/Typography";
import { useState } from "react";

import type { AdminUser } from "@/features/access-control/types";
import { OwnerPicker } from "@/features/shops/OwnerPicker";

import { foodAdminApi } from "../api";
import { ChangeDialog, type CloseDialog, ConfirmChange } from "../ChangeDialog";
import { useFoodChange } from "../hooks";
import { memberRoleLabels, options, previousOwnerLabels } from "../labels";
import type {
  FoodMember,
  FoodMemberInput,
  FoodMemberRole,
  FoodOutletListItem,
  FoodPreviousOwner,
} from "../types";

export type OpenMemberDialog =
  | { kind: "add" }
  | {
      kind: "role" | "outlets" | "transfer" | "revoke" | "restore";
      /** As it was when the dialog opened. */
      member: FoodMember;
      name: string;
    };

interface Shared {
  outlets: FoodOutletListItem[];
  onClose: CloseDialog;
}

export function MemberDialog({
  dialog,
  businessId,
  members,
  outlets,
  nameOf,
  onClose,
}: Shared & {
  dialog: OpenMemberDialog;
  businessId: string;
  members: FoodMember[];
  nameOf: (member: FoodMember) => string;
}) {
  if (dialog.kind === "add") {
    return <AddMemberDialog businessId={businessId} outlets={outlets} onClose={onClose} />;
  }
  const { kind, member, name } = dialog;
  switch (kind) {
    case "role":
      return <RoleDialog member={member} name={name} onClose={onClose} />;
    case "outlets":
      return (
        <MemberOutletsDialog member={member} name={name} outlets={outlets} onClose={onClose} />
      );
    case "transfer":
      return (
        <TransferDialog
          owner={member}
          name={name}
          candidates={members.filter(
            (other) => other.isActive && other.accountIsActive && other.role !== "owner",
          )}
          nameOf={nameOf}
          onClose={onClose}
        />
      );
    case "revoke":
      return (
        <ConfirmChange
          title={`Revoke the access of ${name}?`}
          submitLabel="Revoke access"
          tone="danger"
          run={() => foodAdminApi.revokeMember(member)}
          done={`The access of ${name} was revoked.`}
          onClose={onClose}
        >
          The member loses access to this business at once, and the assigned outlets are removed.
        </ConfirmChange>
      );
    case "restore":
      return (
        <ConfirmChange
          title={`Restore the membership of ${name}?`}
          submitLabel="Restore"
          run={() => foodAdminApi.restoreMember(member)}
          done={`The membership of ${name} was restored.`}
          onClose={onClose}
        >
          The member gets the earlier role back, but no outlets. Assign them afterwards.
        </ConfirmChange>
      );
  }
}

function RoleField({
  value,
  onChange,
}: {
  value: FoodMemberRole;
  onChange: (role: FoodMemberRole) => void;
}) {
  return (
    <TextField
      label="Role"
      select
      required
      value={value}
      onChange={(event) => onChange(event.target.value as FoodMemberRole)}
      helperText="An owner reaches every outlet. A manager and kitchen staff reach only assigned ones."
    >
      {options(memberRoleLabels).map((role) => (
        <MenuItem key={role.value} value={role.value}>
          {role.label}
        </MenuItem>
      ))}
    </TextField>
  );
}

function OutletChoice({
  outlets,
  value,
  onChange,
}: {
  outlets: FoodOutletListItem[];
  value: string[];
  onChange: (outletIds: string[]) => void;
}) {
  const assignable = outlets.filter((outlet) => !outlet.isArchived);
  if (assignable.length === 0) {
    return (
      <Typography color="text.secondary">
        This business has no outlet yet. Outlets can be assigned later.
      </Typography>
    );
  }
  return (
    <FormGroup aria-label="Outlets">
      {assignable.map(({ id, name, city }) => (
        <FormControlLabel
          key={id}
          label={`${name}, ${city}`}
          control={
            <Checkbox
              checked={value.includes(id)}
              onChange={(_, checked) =>
                onChange(checked ? [...value, id] : value.filter((other) => other !== id))
              }
            />
          }
        />
      ))}
    </FormGroup>
  );
}

function AddMemberDialog({ businessId, outlets, onClose }: Shared & { businessId: string }) {
  const change = useFoodChange((input: FoodMemberInput) =>
    foodAdminApi.addMember(businessId, input),
  );
  const [user, setUser] = useState<AdminUser | null>(null);
  const [missing, setMissing] = useState(false);
  const [role, setRole] = useState<FoodMemberRole>("manager");
  const [outletIds, setOutletIds] = useState<string[]>([]);
  return (
    <ChangeDialog
      title="Add member"
      submitLabel="Add member"
      change={change}
      onSubmit={(event) => {
        event.preventDefault();
        setMissing(!user);
        if (!user) return;
        change.mutate(
          { userId: user.id, role, outletIds: role === "owner" ? [] : outletIds },
          { onSuccess: () => onClose(`${user.displayName ?? "The account"} was added.`) },
        );
      }}
      onClose={onClose}
    >
      <OwnerPicker
        anyAccount
        label="Account"
        value={user}
        onChange={(next) => {
          setUser(next);
          setMissing(false);
        }}
        error={missing ? "Choose an account." : undefined}
      />
      <RoleField value={role} onChange={setRole} />
      {role === "owner" ? null : (
        <OutletChoice outlets={outlets} value={outletIds} onChange={setOutletIds} />
      )}
    </ChangeDialog>
  );
}

function RoleDialog({
  member,
  name,
  onClose,
}: {
  member: FoodMember;
  name: string;
  onClose: CloseDialog;
}) {
  const change = useFoodChange((role: FoodMemberRole) => foodAdminApi.changeRole(member, role));
  const [role, setRole] = useState(member.role);
  return (
    <ChangeDialog
      title={`Change the role of ${name}`}
      submitLabel="Change role"
      change={change}
      submitDisabled={role === member.role}
      onSubmit={(event) => {
        event.preventDefault();
        change.mutate(role, { onSuccess: () => onClose(`The role of ${name} was changed.`) });
      }}
      onClose={onClose}
    >
      <RoleField value={role} onChange={setRole} />
      {role === "owner" && member.role !== "owner" ? (
        <Alert severity="info" role="note">
          The outlet assignments are removed, because an owner reaches every outlet.
        </Alert>
      ) : null}
    </ChangeDialog>
  );
}

function MemberOutletsDialog({
  member,
  name,
  outlets,
  onClose,
}: Shared & { member: FoodMember; name: string }) {
  const change = useFoodChange((ids: string[]) => foodAdminApi.assignOutlets(member, ids));
  // An archived outlet cannot be assigned any more, so an old assignment to one is not sent again. One
  // that is missing in the list may only be newer than the list: it is kept.
  const [outletIds, setOutletIds] = useState(() =>
    member.outletIds.filter(
      (id) => !outlets.some((outlet) => outlet.id === id && outlet.isArchived),
    ),
  );
  return (
    <ChangeDialog
      title={`Outlets of ${name}`}
      submitLabel="Save outlets"
      change={change}
      onSubmit={(event) => {
        event.preventDefault();
        change.mutate(outletIds, {
          onSuccess: () => onClose(`The outlets of ${name} were saved.`),
        });
      }}
      onClose={onClose}
    >
      <OutletChoice outlets={outlets} value={outletIds} onChange={setOutletIds} />
    </ChangeDialog>
  );
}

function TransferDialog({
  owner,
  name,
  candidates,
  nameOf,
  onClose,
}: {
  owner: FoodMember;
  name: string;
  candidates: FoodMember[];
  nameOf: (member: FoodMember) => string;
  onClose: CloseDialog;
}) {
  const change = useFoodChange((input: { to: string; previousOwner: FoodPreviousOwner }) =>
    foodAdminApi.transferOwnership(owner, input.to, input.previousOwner),
  );
  const [to, setTo] = useState("");
  const [previousOwner, setPreviousOwner] = useState<FoodPreviousOwner | "">("");
  return (
    <ChangeDialog
      title={`Transfer the ownership of ${name}`}
      submitLabel="Transfer ownership"
      tone="danger"
      change={change}
      submitDisabled={!to || !previousOwner}
      onSubmit={(event) => {
        event.preventDefault();
        if (!to || !previousOwner) return;
        change.mutate(
          { to, previousOwner },
          { onSuccess: () => onClose("The ownership was transferred.") },
        );
      }}
      onClose={onClose}
    >
      {candidates.length === 0 ? (
        <Alert severity="info" role="note">
          There is no other active member. Add the new owner as a member first.
        </Alert>
      ) : null}
      <TextField
        label="New owner"
        select
        required
        value={to}
        onChange={(event) => setTo(event.target.value)}
        disabled={candidates.length === 0}
      >
        {candidates.map((member) => (
          <MenuItem key={member.id} value={member.id}>
            {nameOf(member)}
          </MenuItem>
        ))}
      </TextField>
      <TextField
        label={`What happens to ${name}`}
        select
        required
        value={previousOwner}
        onChange={(event) => setPreviousOwner(event.target.value as FoodPreviousOwner)}
      >
        {options(previousOwnerLabels).map(({ value, label }) => (
          <MenuItem key={value} value={value}>
            {label}
          </MenuItem>
        ))}
      </TextField>
    </ChangeDialog>
  );
}
