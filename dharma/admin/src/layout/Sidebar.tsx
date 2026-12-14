import Box from "@mui/material/Box";
import Chip from "@mui/material/Chip";
import List from "@mui/material/List";
import ListItemButton from "@mui/material/ListItemButton";
import ListItemIcon from "@mui/material/ListItemIcon";
import ListItemText from "@mui/material/ListItemText";
import ListSubheader from "@mui/material/ListSubheader";
import Typography from "@mui/material/Typography";
import { NavLink, useLocation } from "react-router";

import { useAuth } from "@/features/auth/authContext";

import { navigationFor } from "./navigation";

export function Sidebar({ onNavigate }: { onNavigate?: () => void }) {
  const { roles } = useAuth();
  const { pathname } = useLocation();
  const sections = navigationFor(roles);

  return (
    <Box sx={{ display: "flex", flexDirection: "column", height: "100%" }}>
      <Box sx={{ px: 3, height: 64, display: "flex", alignItems: "center" }}>
        <Typography variant="h3" component="p" color="primary" sx={{ fontWeight: 700 }}>
          Dharma Admin
        </Typography>
      </Box>
      <Box
        component="nav"
        aria-label="Main navigation"
        sx={{ flex: 1, overflowY: "auto", px: 1.5, pb: 2 }}
      >
        {sections.map((section, index) => (
          <List
            key={section.title ?? index}
            dense
            subheader={
              section.title ? (
                <ListSubheader
                  component="div"
                  disableSticky
                  sx={{ bgcolor: "transparent", lineHeight: "32px", mt: 1 }}
                >
                  {section.title}
                </ListSubheader>
              ) : undefined
            }
          >
            {section.items.map((item) => {
              const selected =
                item.path === "/" ? pathname === "/" : pathname.startsWith(item.path);
              return (
                <ListItemButton
                  key={item.path}
                  component={NavLink}
                  to={item.path}
                  end={item.path === "/"}
                  selected={selected}
                  aria-current={selected ? "page" : undefined}
                  onClick={onNavigate}
                  sx={{ mb: 0.5 }}
                >
                  <ListItemIcon sx={{ minWidth: 40 }}>{item.icon}</ListItemIcon>
                  <ListItemText primary={item.label} />
                  {item.availability === "planned" ? (
                    <Chip
                      label="Planned"
                      size="small"
                      variant="outlined"
                      sx={{ ml: 1, height: 22 }}
                    />
                  ) : null}
                </ListItemButton>
              );
            })}
          </List>
        ))}
      </Box>
    </Box>
  );
}
