import Checkbox from "@mui/material/Checkbox";
import FormControlLabel from "@mui/material/FormControlLabel";
import FormGroup from "@mui/material/FormGroup";
import { useState } from "react";

import { ChangeDialog, type CloseDialog } from "../ChangeDialog";
import { useFoodChange } from "../hooks";
import type { FoodOutlet, FoodServices } from "../types";

const labels: [keyof FoodServices, string][] = [
  ["dineIn", "Dine-in"],
  ["takeaway", "Takeaway"],
  ["delivery", "Delivery"],
];

export function ServicesDialog({
  outlet,
  run,
  onClose,
}: {
  outlet: FoodOutlet;
  run: (services: FoodServices) => Promise<unknown>;
  onClose: CloseDialog;
}) {
  const change = useFoodChange(run);
  const [services, setServices] = useState<FoodServices>(
    outlet.outlet.services ?? { dineIn: false, takeaway: false, delivery: false },
  );
  const offered = labels.filter(
    ([key]) => key !== "dineIn" || outlet.outlet.kind !== "cloud_kitchen",
  );
  return (
    <ChangeDialog
      title="Services"
      submitLabel="Save services"
      change={change}
      onSubmit={(event) => {
        event.preventDefault();
        change.mutate(services, { onSuccess: () => onClose("The services were saved.") });
      }}
      onClose={onClose}
    >
      <FormGroup aria-label="Services">
        {offered.map(([key, label]) => (
          <FormControlLabel
            key={key}
            label={label}
            control={
              <Checkbox
                checked={services[key]}
                onChange={(_, checked) => setServices((now) => ({ ...now, [key]: checked }))}
              />
            }
          />
        ))}
      </FormGroup>
    </ChangeDialog>
  );
}
