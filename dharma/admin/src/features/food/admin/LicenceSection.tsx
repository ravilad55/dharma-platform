import { zodResolver } from "@hookform/resolvers/zod";
import Alert from "@mui/material/Alert";
import Button from "@mui/material/Button";
import MenuItem from "@mui/material/MenuItem";
import TextField from "@mui/material/TextField";
import Typography from "@mui/material/Typography";
import { useState } from "react";
import { useForm } from "react-hook-form";

import { FormTextField } from "@/components/FormTextField";
import { applyServerFieldErrors } from "@/components/serverFieldErrors";
import { formatDateTime } from "@/features/shops/format";

import { foodAdminApi } from "../api";
import { ChangeDialog, type CloseDialog, ConfirmChange } from "../ChangeDialog";
import { useFoodChange } from "../hooks";
import { labelOf, licenceRefusalLabels } from "../labels";
import { licenceRefusalReasons, licenceSchema, type LicenceValues } from "../rules";
import { Facts, Section } from "../Section";
import { formatDay } from "../time";
import type { AdminFoodOutlet, FoodLicenceRefusalReason } from "../types";
import { AccountName } from "./AccountName";

/**
 * The FSSAI licence of an outlet: what was submitted, what was verified, and the last refusal. The
 * administrator compares it with the official register; the portal records the result and judges nothing.
 */
export function LicenceSection({
  outlet,
  readOnly,
  notify,
}: {
  outlet: AdminFoodOutlet;
  readOnly: boolean;
  notify: CloseDialog;
}) {
  const [dialog, setDialog] = useState<{
    kind: "submit" | "accept" | "refuse";
    outlet: AdminFoodOutlet;
  } | null>(null);
  const close: CloseDialog = (message) => {
    setDialog(null);
    notify(message);
  };
  const { lastRefusal, submitted, verified } = outlet.licence;
  const open = (kind: "submit" | "accept" | "refuse", label: string) => (
    <Button size="small" variant="outlined" onClick={() => setDialog({ kind, outlet })}>
      {label}
    </Button>
  );

  return (
    <Section
      title="FSSAI licence"
      actions={
        readOnly ? null : (
          <>
            {submitted ? open("accept", "Accept") : null}
            {submitted ? open("refuse", "Refuse") : null}
            {open("submit", submitted ? "Replace the submission" : "Submit a licence")}
          </>
        )
      }
    >
      {lastRefusal ? (
        <Alert severity="warning" role="note" sx={{ mb: 2 }}>
          The last submission was refused on {formatDateTime(lastRefusal.refusedAtUtc)}:{" "}
          {labelOf(licenceRefusalLabels, lastRefusal.reason)}.
        </Alert>
      ) : null}
      <Typography variant="h3">Waiting for review</Typography>
      {submitted ? (
        <Facts
          items={[
            ["Number", submitted.number],
            ["Last valid day", formatDay(submitted.expiresOn)],
            ["Submitted on", formatDateTime(submitted.submittedAtUtc)],
            ["Submitted by", <AccountName key="by" userId={submitted.submittedByUserId} />],
          ]}
        />
      ) : (
        <Typography color="text.secondary">No licence waits for a review.</Typography>
      )}
      <Typography variant="h3" sx={{ mt: 2 }}>
        Verified
      </Typography>
      {verified ? (
        <Facts
          items={[
            ["Number", verified.number],
            ["Last valid day", formatDay(verified.expiresOn)],
            ["Verified on", formatDateTime(verified.verifiedAtUtc)],
            ["Verified by", <AccountName key="by" userId={verified.verifiedByUserId} />],
          ]}
        />
      ) : (
        <Typography color="text.secondary">No licence has been verified.</Typography>
      )}

      {dialog?.kind === "submit" ? (
        <SubmitLicenceDialog outlet={dialog.outlet} onClose={close} />
      ) : null}
      {dialog?.kind === "refuse" ? (
        <RefuseLicenceDialog outlet={dialog.outlet} onClose={close} />
      ) : null}
      {dialog?.kind === "accept" ? (
        <ConfirmChange
          title="Accept this licence?"
          submitLabel="Accept licence"
          run={() => foodAdminApi.acceptLicence(dialog.outlet)}
          done="The licence was accepted."
          onClose={close}
        >
          Licence {dialog.outlet.licence.submitted?.number} becomes the verified licence of the
          outlet. Accept it only after you compared it with the official register.
        </ConfirmChange>
      ) : null}
    </Section>
  );
}

function SubmitLicenceDialog({
  outlet,
  onClose,
}: {
  outlet: AdminFoodOutlet;
  onClose: CloseDialog;
}) {
  const change = useFoodChange((input: LicenceValues) => foodAdminApi.submitLicence(outlet, input));
  const form = useForm<LicenceValues>({
    resolver: zodResolver(licenceSchema),
    defaultValues: { number: "", expiresOn: "" },
  });
  return (
    <ChangeDialog
      title="Submit a licence for review"
      submitLabel="Submit licence"
      change={change}
      onSubmit={form.handleSubmit((values) =>
        change.mutate(values, {
          onSuccess: () => onClose("The licence waits for review."),
          onError: (error) => applyServerFieldErrors(error, form.setError, ["number", "expiresOn"]),
        }),
      )}
      onClose={onClose}
    >
      <Typography variant="body2" color="text.secondary">
        It replaces a submission that still waits. The verified licence stays until this one is
        accepted.
      </Typography>
      <FormTextField
        control={form.control}
        name="number"
        label="Licence number"
        required
        helperText="14 digits."
        slotProps={{ htmlInput: { inputMode: "numeric", maxLength: 14 } }}
      />
      <FormTextField
        control={form.control}
        name="expiresOn"
        label="Last valid day"
        type="date"
        required
        slotProps={{ inputLabel: { shrink: true } }}
      />
    </ChangeDialog>
  );
}

function RefuseLicenceDialog({
  outlet,
  onClose,
}: {
  outlet: AdminFoodOutlet;
  onClose: CloseDialog;
}) {
  const change = useFoodChange((reason: FoodLicenceRefusalReason) =>
    foodAdminApi.refuseLicence(outlet, reason),
  );
  const [reason, setReason] = useState<FoodLicenceRefusalReason | "">("");
  return (
    <ChangeDialog
      title="Refuse this licence?"
      submitLabel="Refuse licence"
      tone="danger"
      change={change}
      submitDisabled={!reason}
      onSubmit={(event) => {
        event.preventDefault();
        if (reason) change.mutate(reason, { onSuccess: () => onClose("The licence was refused.") });
      }}
      onClose={onClose}
    >
      <Typography>
        The submission is dropped and the members see the reason. A verified licence is not
        affected.
      </Typography>
      <TextField
        label="Reason"
        select
        required
        value={reason}
        onChange={(event) => setReason(event.target.value as FoodLicenceRefusalReason)}
      >
        {licenceRefusalReasons.map(({ value, label }) => (
          <MenuItem key={value} value={value}>
            {label}
          </MenuItem>
        ))}
      </TextField>
    </ChangeDialog>
  );
}
