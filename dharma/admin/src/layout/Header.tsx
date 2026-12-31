import LogoutIcon from "@mui/icons-material/Logout";
import MenuIcon from "@mui/icons-material/Menu";
import AppBar from "@mui/material/AppBar";
import Avatar from "@mui/material/Avatar";
import Box from "@mui/material/Box";
import Divider from "@mui/material/Divider";
import IconButton from "@mui/material/IconButton";
import ListItemIcon from "@mui/material/ListItemIcon";
import Menu from "@mui/material/Menu";
import MenuItem from "@mui/material/MenuItem";
import Toolbar from "@mui/material/Toolbar";
import Typography from "@mui/material/Typography";
import { useState } from "react";
import { useNavigate } from "react-router";

import { useAuth } from "@/features/auth/authContext";
import { roleLabels } from "@/features/auth/roles";
import { sidebarWidth } from "@/theme/tokens";

function initials(name: string | null | undefined): string {
  const parts = (name ?? "").trim().split(/\s+/).filter(Boolean);
  if (parts.length === 0) return "A";
  return parts
    .slice(0, 2)
    .map((part) => part[0]!.toUpperCase())
    .join("");
}

export function Header({ onOpenNavigation }: { onOpenNavigation: () => void }) {
  const { user, roles, isFoodPartner, isPanditPartner, signOut } = useAuth();
  const navigate = useNavigate();
  const [menuAnchor, setMenuAnchor] = useState<HTMLElement | null>(null);
  const displayName = user?.displayName?.trim() || (roles.length > 0 ? "Admin user" : "Partner");
  const avatarText = initials(user?.displayName);
  const roleLabel = [
    ...roles.map((role) => roleLabels[role]),
    ...(isFoodPartner ? ["Food partner"] : []),
    ...(isPanditPartner ? ["Pandit"] : []),
  ].join(", ");

  return (
    <AppBar
      position="fixed"
      sx={{ width: { md: `calc(100% - ${sidebarWidth}px)` }, ml: { md: `${sidebarWidth}px` } }}
    >
      <Toolbar sx={{ gap: 1, minHeight: 64 }}>
        <IconButton
          edge="start"
          aria-label="Open navigation"
          onClick={onOpenNavigation}
          sx={{ display: { md: "none" } }}
        >
          <MenuIcon />
        </IconButton>
        <Box sx={{ flex: 1 }} />
        <IconButton
          aria-label={`${avatarText}, account menu`}
          aria-haspopup="menu"
          aria-expanded={menuAnchor ? "true" : undefined}
          aria-controls={menuAnchor ? "account-menu" : undefined}
          onClick={(event) => setMenuAnchor(event.currentTarget)}
        >
          <Avatar sx={{ width: 36, height: 36, bgcolor: "primary.main", fontSize: 15 }}>
            {avatarText}
          </Avatar>
        </IconButton>
        <Menu
          id="account-menu"
          anchorEl={menuAnchor}
          open={Boolean(menuAnchor)}
          onClose={() => setMenuAnchor(null)}
          anchorOrigin={{ vertical: "bottom", horizontal: "right" }}
          transformOrigin={{ vertical: "top", horizontal: "right" }}
        >
          <Box sx={{ px: 2, py: 1, minWidth: 220 }}>
            <Typography sx={{ fontWeight: 600 }}>{displayName}</Typography>
            <Typography variant="body2" color="text.secondary">
              {roleLabel}
            </Typography>
          </Box>
          <Divider />
          <MenuItem
            onClick={async () => {
              setMenuAnchor(null);
              await signOut();
              void navigate("/login", { replace: true });
            }}
          >
            <ListItemIcon>
              <LogoutIcon fontSize="small" />
            </ListItemIcon>
            Sign out
          </MenuItem>
        </Menu>
      </Toolbar>
    </AppBar>
  );
}
