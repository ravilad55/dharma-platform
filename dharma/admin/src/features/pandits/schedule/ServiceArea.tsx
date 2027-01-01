import Alert from "@mui/material/Alert";
import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import Checkbox from "@mui/material/Checkbox";
import FormControlLabel from "@mui/material/FormControlLabel";
import TextField from "@mui/material/TextField";
import Typography from "@mui/material/Typography";
import { useState } from "react";

import type { CloseDialog } from "@/features/food/ChangeDialog";
import { Section } from "@/features/food/Section";

import { usePanditChange } from "../hooks";
import { scheduleAdminApi } from "./api";
import { LongList } from "./LongList";
import { counted, limits, readPostalCodes } from "./rules";
import { ScheduleDialog } from "./ScheduleDialog";
import type { PanditSchedule } from "./types";

const toItems = (codes: string[]) => codes.map((code) => ({ key: code, text: code }));

export function ServiceAreaSection({
  schedule,
  onEdit,
}: {
  schedule: PanditSchedule;
  /** Only administrators change it. */
  onEdit?: () => void;
}) {
  return (
    <Section
      title="Service area"
      actions={
        onEdit ? (
          <Button size="small" variant="outlined" onClick={onEdit}>
            Edit PIN codes
          </Button>
        ) : undefined
      }
    >
      <LongList
        label="Ceremonies take place here"
        one="PIN code"
        items={toItems(schedule.serviceArea)}
        empty="No PIN codes yet, so there are no free times."
      />
    </Section>
  );
}

/** Always sends the whole list. Nothing is taken away without a confirmation that says how much. */
export function ServiceAreaDialog({
  schedule,
  onClose,
}: {
  schedule: PanditSchedule;
  onClose: CloseDialog;
}) {
  const saved = schedule.serviceArea;
  const change = usePanditChange((codes: string[]) =>
    scheduleAdminApi.setServiceArea(schedule, codes),
  );
  const [codes, setCodes] = useState(saved);
  const [text, setText] = useState("");
  const [problem, setProblem] = useState<string | null>(null);
  const [confirmed, setConfirmed] = useState(false);
  const added = codes.filter((code) => !saved.includes(code));
  const removed = saved.filter((code) => !codes.includes(code));

  const replace = (next: string[]) => {
    setCodes(next);
    // Another list needs another look.
    setConfirmed(false);
  };
  const add = () => {
    const read = readPostalCodes(text, codes);
    setProblem(read.problem);
    if (read.problem) return;
    replace([...codes, ...read.codes].sort());
    setText("");
  };

  return (
    <ScheduleDialog
      title="Service area"
      submitLabel="Save PIN codes"
      change={change}
      submitDisabled={removed.length > 0 && !confirmed}
      onSubmit={(event) => {
        event.preventDefault();
        if (text.trim()) {
          setProblem("Press “Add to the list” first, or empty this field.");
          return;
        }
        change.mutate(codes, { onSuccess: () => onClose("The PIN codes were saved.") });
      }}
      onClose={onClose}
    >
      <TextField
        label="Add PIN codes"
        value={text}
        onChange={(event) => {
          setText(event.target.value);
          setProblem(null);
        }}
        multiline
        maxRows={6}
        fullWidth
        error={problem !== null}
        helperText={
          problem ?? "One or many, separated by spaces, commas or lines. You can paste a list."
        }
        slotProps={{ htmlInput: { inputMode: "numeric", autoComplete: "off" } }}
      />
      <Box sx={{ display: "flex", flexWrap: "wrap", gap: 1 }}>
        <Button variant="outlined" onClick={add}>
          Add to the list
        </Button>
        {codes.length > 0 ? (
          <Button color="error" onClick={() => replace([])}>
            Empty the list
          </Button>
        ) : null}
        {added.length + removed.length > 0 ? (
          <Button onClick={() => replace(saved)}>Undo all changes</Button>
        ) : null}
      </Box>
      <LongList
        label="In the list"
        one="PIN code"
        items={toItems(codes)}
        empty="The list is empty. Without a PIN code there are no free times."
        onRemove={(code) => replace(codes.filter((other) => other !== code))}
      />
      <Typography role="status" variant="body2">
        {codes.length} of at most {limits.postalCodes} PIN codes: {added.length} added,{" "}
        {removed.length} removed.
      </Typography>
      {removed.length > 0 ? (
        <Alert severity="warning" role="note">
          <LongList
            label="Will be taken away"
            one="PIN code"
            items={toItems(removed)}
            empty="Nothing"
          />
          <FormControlLabel
            control={
              <Checkbox checked={confirmed} onChange={(_, checked) => setConfirmed(checked)} />
            }
            label={`Yes, take away ${counted(removed.length, "PIN code")}. Confirmed ceremonies stay.`}
          />
        </Alert>
      ) : null}
    </ScheduleDialog>
  );
}
