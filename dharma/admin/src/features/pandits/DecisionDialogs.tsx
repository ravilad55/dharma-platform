import { zodResolver } from "@hookform/resolvers/zod";
import Alert from "@mui/material/Alert";
import FormControl from "@mui/material/FormControl";
import FormControlLabel from "@mui/material/FormControlLabel";
import FormLabel from "@mui/material/FormLabel";
import MenuItem from "@mui/material/MenuItem";
import Radio from "@mui/material/Radio";
import RadioGroup from "@mui/material/RadioGroup";
import TextField from "@mui/material/TextField";
import Typography from "@mui/material/Typography";
import { type ReactNode, useId, useState } from "react";
import { useForm } from "react-hook-form";

import { FormTextField } from "@/components/FormTextField";
import { applyServerFieldErrors } from "@/components/serverFieldErrors";
import { ChangeDialog, type CloseDialog } from "@/features/food/ChangeDialog";
import { options } from "@/features/food/labels";
import { type DecisionValues, emptyToNull, noteLimit } from "@/features/food/rules";

import { panditAdminApi } from "./api";
import { usePanditChange } from "./hooks";
import { checkLabels, rejectionReasonLabels, verificationMeaning } from "./labels";
import { type CheckOutcomes, checks, reasonSchema, toCheckResults } from "./rules";
import type { AdminPandit, CheckResult, ReasonInput, VerificationCheck } from "./types";

const noteHelp = "Only administrators see it. No phone numbers and no numbers of documents.";

/** The outcome of each check. Nothing is chosen beforehand. */
function Checklist({
  outcomes,
  onChange,
}: {
  outcomes: CheckOutcomes;
  onChange: (outcomes: CheckOutcomes) => void;
}) {
  return checks.map((check) => (
    <CheckField
      key={check}
      check={check}
      passed={outcomes[check]}
      onChange={(passed) => onChange({ ...outcomes, [check]: passed })}
    />
  ));
}

function CheckField({
  check,
  passed,
  onChange,
}: {
  check: VerificationCheck;
  passed: boolean | undefined;
  onChange: (passed: boolean) => void;
}) {
  const id = useId();
  return (
    <FormControl>
      <FormLabel id={id}>{checkLabels[check]}</FormLabel>
      <RadioGroup
        row
        aria-labelledby={id}
        name={check}
        value={passed === undefined ? "" : passed ? "passed" : "failed"}
        onChange={(_, value) => onChange(value === "passed")}
      >
        <FormControlLabel value="passed" control={<Radio size="small" />} label="Passed" />
        <FormControlLabel value="failed" control={<Radio size="small" />} label="Not passed" />
      </RadioGroup>
    </FormControl>
  );
}

export function VerifyDialog({ pandit, onClose }: { pandit: AdminPandit; onClose: CloseDialog }) {
  const change = usePanditChange((input: { checks: CheckResult[]; note: string | null }) =>
    panditAdminApi.verify(pandit, input),
  );
  const [outcomes, setOutcomes] = useState<CheckOutcomes>({});
  const [note, setNote] = useState("");
  const incomplete = checks.filter((check) => outcomes[check] !== true);
  const tooLong = note.trim().length > noteLimit;
  return (
    <ChangeDialog
      title={`Verify ${pandit.profile.displayName}`}
      submitLabel="Verify"
      change={change}
      submitDisabled={incomplete.length > 0 || tooLong}
      onSubmit={(event) => {
        event.preventDefault();
        if (incomplete.length > 0 || tooLong) return;
        change.mutate(
          { checks: toCheckResults(outcomes), note: emptyToNull(note.trim()) },
          { onSuccess: () => onClose("The Pandit was verified.") },
        );
      }}
      onClose={onClose}
    >
      <Typography>
        Record what you checked yourself. Do not store copies or numbers of identity documents.{" "}
        {verificationMeaning}
      </Typography>
      <Checklist outcomes={outcomes} onChange={setOutcomes} />
      <Alert severity={incomplete.length > 0 ? "warning" : "success"} role="status">
        {incomplete.length > 0
          ? `Every check must be passed. Still open: ${incomplete.map((check) => checkLabels[check]).join(", ")}. If a check failed, reject instead.`
          : "All four checks are passed."}
      </Alert>
      <TextField
        label="Internal note"
        value={note}
        onChange={(event) => setNote(event.target.value)}
        multiline
        minRows={2}
        error={tooLong}
        helperText={tooLong ? `Use ${noteLimit} characters or fewer.` : noteHelp}
      />
    </ChangeDialog>
  );
}

/** A reason, and a note for "Other". */
export function ReasonDialog<TReason extends string>({
  title,
  submitLabel,
  reasons,
  run,
  done,
  onClose,
  children,
}: {
  title: string;
  submitLabel: string;
  reasons: Record<TReason, string>;
  run: (input: ReasonInput<TReason>) => Promise<unknown>;
  done: string;
  onClose: CloseDialog;
  children: ReactNode;
}) {
  const change = usePanditChange(run);
  const form = useForm<DecisionValues>({
    resolver: zodResolver(reasonSchema),
    defaultValues: { reason: "", note: "" },
  });
  const choices = options(reasons);
  return (
    <ChangeDialog
      title={title}
      submitLabel={submitLabel}
      tone="danger"
      change={change}
      onSubmit={form.handleSubmit(({ reason, note }) => {
        const chosen = choices.find(({ value }) => value === reason);
        if (!chosen) return;
        change.mutate(
          { reason: chosen.value, note: emptyToNull(note) },
          {
            onSuccess: () => onClose(done),
            onError: (error) => applyServerFieldErrors(error, form.setError, ["reason", "note"]),
          },
        );
      })}
      onClose={onClose}
    >
      <Typography component="div">{children}</Typography>
      <FormTextField control={form.control} name="reason" label="Reason" select required>
        {choices.map(({ value, label }) => (
          <MenuItem key={value} value={value}>
            {label}
          </MenuItem>
        ))}
      </FormTextField>
      <FormTextField
        control={form.control}
        name="note"
        label="Internal note"
        multiline
        minRows={2}
        helperText={`Required for "Other". ${noteHelp}`}
      />
    </ChangeDialog>
  );
}

export function RejectDialog({ pandit, onClose }: { pandit: AdminPandit; onClose: CloseDialog }) {
  const [outcomes, setOutcomes] = useState<CheckOutcomes>({});
  return (
    <ReasonDialog
      title={`Reject the verification of ${pandit.profile.displayName}?`}
      submitLabel="Reject"
      reasons={rejectionReasonLabels}
      run={(input) => panditAdminApi.reject(pandit, { ...input, checks: toCheckResults(outcomes) })}
      done="The verification was rejected."
      onClose={onClose}
    >
      <Typography sx={{ mb: 2 }}>
        The Pandit sees that the verification was rejected, but not the reason. It can be reopened
        later. Record the checks that you made, if any.
      </Typography>
      <Checklist outcomes={outcomes} onChange={setOutcomes} />
    </ReasonDialog>
  );
}
