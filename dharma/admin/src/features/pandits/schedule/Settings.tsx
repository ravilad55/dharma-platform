import Alert from "@mui/material/Alert";
import Button from "@mui/material/Button";
import MenuItem from "@mui/material/MenuItem";
import TextField from "@mui/material/TextField";
import { type ReactNode, useState } from "react";

import { getErrorCode } from "@/api/errors";
import type { CloseDialog } from "@/features/food/ChangeDialog";
import { labelOf } from "@/features/food/labels";
import { Facts, Section } from "@/features/food/Section";
import { formatDateTime } from "@/features/shops/format";

import { usePanditChange } from "../hooks";
import { ProviderStatusChip, VerificationStatusChip } from "../PanditChips";
import type { ProviderStatus, VerificationStatus } from "../types";
import { scheduleAdminApi } from "./api";
import { changedByLabels } from "./labels";
import { counted, describeDuration, travelBuffers } from "./rules";
import { ScheduleDialog } from "./ScheduleDialog";
import type { PanditSchedule, ScheduleSettings } from "./types";

/** The state of everything that free times depend on, in one place. */
export function ScheduleOverview({
  schedule,
  providerStatus,
  verificationStatus,
  onEdit,
  children,
}: {
  schedule: PanditSchedule;
  providerStatus: ProviderStatus;
  verificationStatus: VerificationStatus;
  /** Only administrators change time zone and travel pause. */
  onEdit?: () => void;
  children?: ReactNode;
}) {
  const { periods, lastChange } = schedule;
  const workingDays = new Set(periods.map(({ day }) => day)).size;
  return (
    <Section
      title="Overview"
      actions={
        onEdit ? (
          <Button size="small" variant="outlined" onClick={onEdit}>
            Edit time zone and travel pause
          </Button>
        ) : undefined
      }
    >
      {children}
      <Facts
        items={[
          ["Status", <ProviderStatusChip key="status" status={providerStatus} />],
          [
            "Verification",
            <VerificationStatusChip key="verification" status={verificationStatus} />,
          ],
          ["Time zone", <strong key="zone">{schedule.timeZone}</strong>],
          ["Travel pause after a ceremony", describeDuration(schedule.travelBufferMinutes)],
          [
            "Weekly hours",
            workingDays === 0 ? "None yet" : `${counted(workingDays, "working day")} a week`,
          ],
          ["PIN codes", schedule.serviceArea.length],
          ["Poojas", schedule.poojas.length],
          [
            "Last change",
            lastChange
              ? `${formatDateTime(lastChange.atUtc)}, by ${labelOf(changedByLabels, lastChange.by)}`
              : "Nothing was entered yet",
          ],
        ]}
      />
    </Section>
  );
}

export function SettingsDialog({
  schedule,
  onClose,
}: {
  schedule: PanditSchedule;
  onClose: CloseDialog;
}) {
  const change = usePanditChange((settings: ScheduleSettings) =>
    scheduleAdminApi.setSettings(schedule, settings),
  );
  const [timeZone, setTimeZone] = useState(schedule.timeZone);
  const [buffer, setBuffer] = useState(schedule.travelBufferMinutes);
  const [submitted, setSubmitted] = useState(false);
  const entered = timeZone.trim();
  const problem =
    submitted && !entered
      ? "Enter a time zone."
      : getErrorCode(change.error) === "time_zone_unknown" && change.variables?.timeZone === entered
        ? "This time zone is unknown."
        : null;
  return (
    <ScheduleDialog
      title="Time zone and travel pause"
      submitLabel="Save"
      change={change}
      onSubmit={(event) => {
        event.preventDefault();
        setSubmitted(true);
        if (!entered) return;
        change.mutate(
          { timeZone: entered, travelBufferMinutes: buffer },
          { onSuccess: () => onClose("The time zone and the travel pause were saved.") },
        );
      }}
      onClose={onClose}
    >
      <TextField
        label="Time zone"
        required
        value={timeZone}
        onChange={(event) => setTimeZone(event.target.value)}
        error={problem !== null}
        helperText={problem ?? "A name such as Asia/Kolkata, spelled exactly."}
        slotProps={{ htmlInput: { autoComplete: "off", spellCheck: false, maxLength: 64 } }}
      />
      {entered && entered !== schedule.timeZone ? (
        <Alert severity="warning" role="note">
          All hours and exceptions keep their clock times, but mean times in {entered} from now on.
        </Alert>
      ) : null}
      <TextField
        label="Travel pause after a ceremony"
        select
        value={buffer}
        onChange={(event) => setBuffer(Number(event.target.value))}
        helperText="This long, the Pandit is not offered for the next ceremony."
      >
        {travelBuffers.map((minutes) => (
          <MenuItem key={minutes} value={minutes}>
            {describeDuration(minutes)}
          </MenuItem>
        ))}
      </TextField>
    </ScheduleDialog>
  );
}
