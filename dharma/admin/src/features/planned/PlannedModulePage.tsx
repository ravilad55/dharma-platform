import ConstructionOutlinedIcon from "@mui/icons-material/ConstructionOutlined";
import Card from "@mui/material/Card";
import CardContent from "@mui/material/CardContent";
import List from "@mui/material/List";
import ListItem from "@mui/material/ListItem";
import ListItemText from "@mui/material/ListItemText";
import Stack from "@mui/material/Stack";
import Typography from "@mui/material/Typography";

import { PageHeader } from "@/components/PageHeader";

import { type PlannedModuleKey, plannedModules } from "./modules";

export function PlannedModulePage({ moduleKey }: { moduleKey: PlannedModuleKey }) {
  const module = plannedModules[moduleKey];

  return (
    <>
      <PageHeader title={module.title} description={module.summary} />
      <Card>
        <CardContent>
          <Stack direction="row" spacing={1.5} sx={{ alignItems: "center", mb: 1 }}>
            <ConstructionOutlinedIcon color="secondary" aria-hidden />
            <Typography variant="h3" component="h2">
              Not available yet
            </Typography>
          </Stack>
          <Typography color="text.secondary">
            This section needs backend support that does not exist yet. It will be enabled once the
            Dharma API provides:
          </Typography>
          <List dense>
            {module.requiredCapabilities.map((capability) => (
              <ListItem
                key={capability}
                sx={{ display: "list-item", listStyleType: "disc", ml: 3, pl: 0.5 }}
              >
                <ListItemText primary={capability} />
              </ListItem>
            ))}
          </List>
        </CardContent>
      </Card>
    </>
  );
}
