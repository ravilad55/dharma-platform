import Alert from "@mui/material/Alert";
import Button from "@mui/material/Button";
import Checkbox from "@mui/material/Checkbox";
import FormControlLabel from "@mui/material/FormControlLabel";
import Typography from "@mui/material/Typography";
import { useState } from "react";

import type { CloseDialog } from "@/features/food/ChangeDialog";
import { Section } from "@/features/food/Section";

import { usePanditChange } from "../hooks";
import { scheduleAdminApi } from "./api";
import { LongList } from "./LongList";
import { type FoundPooja, PoojaSearch } from "./PoojaSearch";
import { counted, limits } from "./rules";
import { ScheduleDialog } from "./ScheduleDialog";
import type { PanditSchedule, PerformedPooja } from "./types";

const toItems = (poojas: PerformedPooja[]) =>
  poojas.map(({ poojaId, name, isPublished }) => ({
    key: poojaId,
    text: name,
    note: isPublished ? undefined : "not published",
  }));

export function PerformedPoojasSection({
  schedule,
  onEdit,
}: {
  schedule: PanditSchedule;
  /** Only administrators change it. */
  onEdit?: () => void;
}) {
  const unpublished = schedule.poojas.filter(({ isPublished }) => !isPublished).length;
  return (
    <Section
      title="Poojas"
      actions={
        onEdit ? (
          <Button size="small" variant="outlined" onClick={onEdit}>
            Edit Poojas
          </Button>
        ) : undefined
      }
    >
      {unpublished > 0 ? (
        <Alert severity="info" role="note" sx={{ mb: 1 }}>
          {counted(unpublished, "Pooja is", "Poojas are")} not published. There are no free times
          for a Pooja until it is published.
        </Alert>
      ) : null}
      <LongList
        label="This Pandit performs"
        one="Pooja"
        items={toItems(schedule.poojas)}
        empty="No Poojas yet, so there are no free times."
      />
    </Section>
  );
}

/** Always sends the whole list. */
export function PerformedPoojasDialog({
  schedule,
  onClose,
}: {
  schedule: PanditSchedule;
  onClose: CloseDialog;
}) {
  const saved = schedule.poojas;
  const change = usePanditChange((ids: string[]) => scheduleAdminApi.setPoojas(schedule, ids));
  const [poojas, setPoojas] = useState<FoundPooja[]>(saved);
  const [onlyPublished, setOnlyPublished] = useState(true);
  const [confirmed, setConfirmed] = useState(false);
  const ids = poojas.map(({ poojaId }) => poojaId);
  const removed = saved.filter(({ poojaId }) => !ids.includes(poojaId));
  const added = ids.filter((id) => !saved.some(({ poojaId }) => poojaId === id));
  const isFull = poojas.length >= limits.poojas;
  const replace = (next: FoundPooja[]) => {
    setPoojas(next);
    setConfirmed(false);
  };
  return (
    <ScheduleDialog
      title="Poojas of this Pandit"
      submitLabel="Save Poojas"
      change={change}
      submitDisabled={removed.length > 0 && !confirmed}
      onSubmit={(event) => {
        event.preventDefault();
        change.mutate(ids, { onSuccess: () => onClose("The Poojas were saved.") });
      }}
      onClose={onClose}
    >
      {isFull ? (
        <Alert severity="info" role="note">
          The list has {limits.poojas} Poojas, which is the limit.
        </Alert>
      ) : (
        <>
          <PoojaSearch
            label="Add a Pooja"
            value={null}
            collects
            onlyPublished={onlyPublished}
            chosen={ids}
            onChange={(pooja) => {
              if (pooja) replace([...poojas, pooja].sort((a, b) => a.name.localeCompare(b.name)));
            }}
            helperText="Type a name, then choose it. It is added to the list below."
          />
          <FormControlLabel
            control={
              <Checkbox
                checked={onlyPublished}
                onChange={(_, checked) => setOnlyPublished(checked)}
              />
            }
            label="Search published Poojas only"
          />
        </>
      )}
      <LongList
        label="In the list"
        one="Pooja"
        items={toItems(poojas)}
        empty="The list is empty. Without a Pooja there are no free times."
        onRemove={(id) => replace(poojas.filter(({ poojaId }) => poojaId !== id))}
      />
      <Typography role="status" variant="body2">
        {poojas.length} of at most {limits.poojas} Poojas: {added.length} added, {removed.length}{" "}
        removed.
      </Typography>
      {removed.length > 0 ? (
        <Alert severity="warning" role="note">
          <LongList
            label="Will be taken away"
            one="Pooja"
            items={toItems(removed)}
            empty="Nothing"
          />
          <FormControlLabel
            control={
              <Checkbox checked={confirmed} onChange={(_, checked) => setConfirmed(checked)} />
            }
            label={`Yes, take away ${counted(removed.length, "Pooja")}. Confirmed ceremonies stay.`}
          />
        </Alert>
      ) : null}
    </ScheduleDialog>
  );
}
