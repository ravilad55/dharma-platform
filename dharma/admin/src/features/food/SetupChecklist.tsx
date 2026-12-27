import CheckCircleOutlineIcon from "@mui/icons-material/CheckCircleOutlined";
import RadioButtonUncheckedIcon from "@mui/icons-material/RadioButtonUncheckedOutlined";
import List from "@mui/material/List";
import ListItem from "@mui/material/ListItem";
import ListItemIcon from "@mui/material/ListItemIcon";
import ListItemText from "@mui/material/ListItemText";

import type { SetupStep } from "./setup";

export function SetupChecklist({ steps }: { steps: SetupStep[] }) {
  return (
    <List dense disablePadding aria-label="Setup">
      {steps.map(({ label, done, detail }) => (
        <ListItem key={label} disableGutters>
          <ListItemIcon sx={{ minWidth: 36, color: done ? "success.main" : "text.secondary" }}>
            {done ? <CheckCircleOutlineIcon /> : <RadioButtonUncheckedIcon />}
          </ListItemIcon>
          <ListItemText primary={`${label}: ${done ? "done" : "open"}`} secondary={detail} />
        </ListItem>
      ))}
    </List>
  );
}
