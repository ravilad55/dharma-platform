import Alert from "@mui/material/Alert";
import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import Dialog from "@mui/material/Dialog";
import DialogActions from "@mui/material/DialogActions";
import DialogContent from "@mui/material/DialogContent";
import DialogTitle from "@mui/material/DialogTitle";
import FormControlLabel from "@mui/material/FormControlLabel";
import Switch from "@mui/material/Switch";
import Typography from "@mui/material/Typography";
import { type ReactNode, useId, useState } from "react";

import { getErrorMessage } from "@/api/errors";

import { useFoodChange } from "../hooks";
import { isOutcomeUnknown, isStale } from "../rules";
import type { PartnerMenuApi } from "./api";
import { obstacleOf } from "./rules";
import type { MenuItem, MenuPart } from "./types";

/**
 * What is sold out, for everybody who works at the outlet. Each switch is saved at once. It goes on from
 * the answer of the server; after somebody else's change nothing more is sent until the user has looked.
 */
export function AvailabilityDialog({
  api,
  item: opened,
  onClose,
}: {
  api: PartnerMenuApi;
  item: MenuItem;
  onClose: () => void;
}) {
  const titleId = useId();
  const [item, setItem] = useState(opened);
  const change = useFoodChange(
    ({ target, id, soldOut }: { target: MenuPart; id: string; soldOut: boolean }) =>
      api.setSoldOut(item, target, id, soldOut),
  );
  const { error, isPending } = change;
  const blocked = isStale(error) || isOutcomeUnknown(error);
  const obstacle = obstacleOf(item);

  const toggle = (target: MenuPart, id: string, label: string, isSoldOut: boolean) => (
    <FormControlLabel
      key={id}
      label={`${label}: ${isSoldOut ? "sold out" : "available"}`}
      sx={{ display: "flex", overflowWrap: "anywhere" }}
      control={
        <Switch
          checked={!isSoldOut}
          disabled={blocked}
          slotProps={{ input: { "aria-label": `${label} available` } }}
          onChange={(_, available) => {
            // One at a time: the next one needs the version of this answer.
            if (!isPending) {
              change.mutate({ target, id, soldOut: !available }, { onSuccess: setItem });
            }
          }}
        />
      }
    />
  );

  return (
    <Dialog open onClose={onClose} aria-labelledby={titleId} fullWidth maxWidth="sm">
      <DialogTitle id={titleId} sx={{ overflowWrap: "anywhere" }}>
        Availability of {item.name}
      </DialogTitle>
      <DialogContent>
        {blocked ? (
          <Alert
            severity="warning"
            action={
              <Button color="inherit" size="small" onClick={onClose}>
                Show the latest
              </Button>
            }
          >
            {isStale(error)
              ? "Somebody else changed the availability after you opened it, so your change was not saved. Look at the latest data, then decide again."
              : "No answer arrived, so this may have been saved already. Check the latest data before you try again."}
          </Alert>
        ) : error ? (
          <Alert severity="error">{getErrorMessage(error)}</Alert>
        ) : null}
        <Typography color="text.secondary" sx={{ mb: 1 }}>
          Every change is saved at once. Nothing becomes available again by itself.
        </Typography>
        {toggle("item", item.id, "Whole dish", item.isSoldOut)}
        {item.variants.length > 0 ? (
          <Group label="Sizes">
            {item.variants.map((variant) =>
              toggle("variant", variant.id, variant.name, variant.isSoldOut),
            )}
          </Group>
        ) : null}
        {item.addOnGroups.map((group) => (
          <Group key={group.id} label={group.name}>
            {group.addOns.map((addOn) => toggle("add_on", addOn.id, addOn.name, addOn.isSoldOut))}
          </Group>
        ))}
        <Typography role="status" sx={{ mt: 2, fontWeight: 600 }}>
          {obstacle ? `Customers cannot order this dish: ${obstacle}.` : "This dish is available."}
        </Typography>
      </DialogContent>
      <DialogActions sx={{ px: 3, pb: 2 }}>
        <Button variant="contained" onClick={onClose}>
          Done
        </Button>
      </DialogActions>
    </Dialog>
  );
}

function Group({ label, children }: { label: string; children: ReactNode }) {
  const id = useId();
  return (
    <Box role="group" aria-labelledby={id} sx={{ mt: 2 }}>
      <Typography id={id} variant="h3">
        {label}
      </Typography>
      {children}
    </Box>
  );
}
