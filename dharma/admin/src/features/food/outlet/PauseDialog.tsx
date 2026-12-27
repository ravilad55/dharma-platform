import FormControlLabel from "@mui/material/FormControlLabel";
import Radio from "@mui/material/Radio";
import RadioGroup from "@mui/material/RadioGroup";
import TextField from "@mui/material/TextField";
import Typography from "@mui/material/Typography";
import { useState } from "react";

import { ChangeDialog, type CloseDialog } from "../ChangeDialog";
import { useFoodChange } from "../hooks";
import { instantAt } from "../time";

/** Stops new orders at once, with or without an end. Pausing a paused outlet changes the end. */
export function PauseDialog({
  timeZone,
  run,
  onClose,
}: {
  timeZone: string;
  run: (until: string | null) => Promise<unknown>;
  onClose: CloseDialog;
}) {
  const change = useFoodChange(run);
  const [timed, setTimed] = useState(false);
  const [until, setUntil] = useState("");
  const [missing, setMissing] = useState(false);
  return (
    <ChangeDialog
      title="Pause the outlet"
      submitLabel="Pause"
      change={change}
      onSubmit={(event) => {
        event.preventDefault();
        const end = timed ? instantAt(until, timeZone) : null;
        setMissing(timed && end === null);
        if (timed && end === null) return;
        change.mutate(end, { onSuccess: () => onClose("The outlet is paused.") });
      }}
      onClose={onClose}
    >
      <Typography>A paused outlet takes no new orders.</Typography>
      <RadioGroup
        aria-label="End of the pause"
        value={timed ? "timed" : "open"}
        onChange={(_, value) => setTimed(value === "timed")}
      >
        <FormControlLabel value="open" control={<Radio />} label="Until somebody resumes" />
        <FormControlLabel value="timed" control={<Radio />} label="Until a certain time" />
      </RadioGroup>
      {timed ? (
        <TextField
          label="Paused until"
          type="datetime-local"
          required
          value={until}
          onChange={(event) => setUntil(event.target.value)}
          error={missing}
          helperText={
            missing ? "Enter a date and a time." : `In the time zone of the outlet (${timeZone}).`
          }
          slotProps={{ inputLabel: { shrink: true } }}
        />
      ) : null}
    </ChangeDialog>
  );
}
