import { zodResolver } from "@hookform/resolvers/zod";
import Alert from "@mui/material/Alert";
import { useState } from "react";
import { type Control, useForm } from "react-hook-form";

import { getErrorCode } from "@/api/errors";
import { FormTextField } from "@/components/FormTextField";
import { applyServerFieldErrors } from "@/components/serverFieldErrors";
import { ChangeDialog, type CloseDialog } from "@/features/food/ChangeDialog";

import { panditAdminApi } from "./api";
import { usePanditChange } from "./hooks";
import {
  isPanditOutcomeUnknown,
  profileFields,
  profileSchema,
  type ProfileValues,
  toProfileInput,
} from "./rules";
import type { AdminPandit, PanditProfileInput } from "./types";

function ProfileFields({ control }: { control: Control<ProfileValues> }) {
  return (
    <>
      <FormTextField
        control={control}
        name="legalName"
        label="Legal name"
        required
        helperText="Only administrators see it."
      />
      <FormTextField
        control={control}
        name="displayName"
        label="Display name"
        required
        helperText="The name for customers later on."
      />
      <FormTextField
        control={control}
        name="description"
        label="Description"
        multiline
        minRows={3}
        helperText="Do not enter phone numbers, email addresses or numbers of identity documents in any field."
      />
      <FormTextField
        control={control}
        name="experienceYears"
        label="Years of experience"
        required
        slotProps={{ htmlInput: { inputMode: "numeric" } }}
      />
      <FormTextField control={control} name="city" label="City" required />
      <FormTextField control={control} name="state" label="State" required />
      <FormTextField
        control={control}
        name="languages"
        label="Languages"
        required
        helperText="Separate languages with commas, for example Marathi, Sanskrit."
      />
    </>
  );
}

export function CreatePanditDialog({
  onCreated,
  onClose,
}: {
  onCreated: (id: string) => void;
  onClose: CloseDialog;
}) {
  // One key for as long as this dialog is open: sending again after a lost answer cannot create a second Pandit.
  const [key] = useState(() => crypto.randomUUID());
  const change = usePanditChange((input: PanditProfileInput) => panditAdminApi.create(input, key));
  const form = useForm<ProfileValues>({
    resolver: zodResolver(profileSchema),
    defaultValues: {
      legalName: "",
      displayName: "",
      description: "",
      experienceYears: "",
      city: "",
      state: "",
      languages: "",
    },
  });
  const created = getErrorCode(change.error) === "idempotency_conflict";
  return (
    <ChangeDialog
      title="New Pandit"
      submitLabel="Create Pandit"
      change={change}
      submitDisabled={created}
      onSubmit={form.handleSubmit((values) =>
        change.mutate(toProfileInput(values), {
          onSuccess: ({ id }) => onCreated(id),
          onError: (error) => applyServerFieldErrors(error, form.setError, profileFields),
        }),
      )}
      onClose={onClose}
    >
      {created ? (
        <Alert severity="warning" role="note">
          The Pandit was created by your first attempt, with the details entered then. Close this
          form, open the Pandit from the list and edit the profile there.
        </Alert>
      ) : isPanditOutcomeUnknown(change.error) ? (
        <Alert severity="info" role="note">
          You can press Create Pandit again without changing anything. No second Pandit is created.
        </Alert>
      ) : (
        <Alert severity="info" role="note">
          The Pandit starts inactive and awaits verification. No account is created here: link an
          existing account afterwards.
        </Alert>
      )}
      <ProfileFields control={form.control} />
    </ChangeDialog>
  );
}

export function EditProfileDialog({
  pandit,
  onClose,
}: {
  pandit: AdminPandit;
  onClose: CloseDialog;
}) {
  const { profile } = pandit;
  const change = usePanditChange((input: PanditProfileInput) =>
    panditAdminApi.updateProfile(pandit, input),
  );
  const form = useForm<ProfileValues>({
    resolver: zodResolver(profileSchema),
    defaultValues: {
      legalName: pandit.legalName,
      displayName: profile.displayName,
      description: profile.description ?? "",
      experienceYears: String(profile.experienceYears),
      city: profile.city,
      state: profile.state,
      languages: profile.languages.join(", "),
    },
  });
  return (
    <ChangeDialog
      title="Edit profile"
      submitLabel="Save profile"
      change={change}
      onSubmit={form.handleSubmit((values) =>
        change.mutate(toProfileInput(values), {
          onSuccess: () => onClose("The profile was saved."),
          onError: (error) => applyServerFieldErrors(error, form.setError, profileFields),
        }),
      )}
      onClose={onClose}
    >
      {pandit.verification.status === "verified" ? (
        <Alert severity="warning" role="note">
          This Pandit is verified, and saving keeps the verification. If the change means another
          person, revoke the verification instead.
        </Alert>
      ) : null}
      <ProfileFields control={form.control} />
    </ChangeDialog>
  );
}
