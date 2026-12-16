import MoreVertIcon from "@mui/icons-material/MoreVert";
import IconButton from "@mui/material/IconButton";
import Menu from "@mui/material/Menu";
import MenuItem from "@mui/material/MenuItem";
import { useId, useState } from "react";

export interface ActionMenuItem {
  label: string;
  onSelect: () => void;
  /** Colours an action that takes something away, such as a deactivation. */
  danger?: boolean;
}

/**
 * The actions on one thing, such as a table row, behind a single "⋮" button: for tables that have
 * no room for a button per action. The menu closes before the action runs, so closing a dialog that
 * the action opened returns focus to the button.
 */
export function ActionMenu({
  label,
  items,
  disabled = false,
}: {
  /** Accessible name of the button and its menu. Say what the actions apply to. */
  label: string;
  items: ActionMenuItem[];
  disabled?: boolean;
}) {
  const buttonId = useId();
  const menuId = useId();
  const [anchor, setAnchor] = useState<HTMLElement | null>(null);

  return (
    <>
      <IconButton
        id={buttonId}
        aria-label={label}
        aria-haspopup="menu"
        aria-expanded={anchor ? "true" : undefined}
        aria-controls={anchor ? menuId : undefined}
        disabled={disabled}
        onClick={(event) => setAnchor(event.currentTarget)}
      >
        <MoreVertIcon />
      </IconButton>
      <Menu
        id={menuId}
        anchorEl={anchor}
        open={Boolean(anchor)}
        onClose={() => setAnchor(null)}
        anchorOrigin={{ vertical: "bottom", horizontal: "right" }}
        transformOrigin={{ vertical: "top", horizontal: "right" }}
        slotProps={{ list: { "aria-labelledby": buttonId } }}
      >
        {items.map((item) => (
          <MenuItem
            key={item.label}
            onClick={() => {
              setAnchor(null);
              item.onSelect();
            }}
            // The darker red stays readable on the grey that marks the item with the keyboard focus.
            sx={item.danger ? { color: "error.dark" } : undefined}
          >
            {item.label}
          </MenuItem>
        ))}
      </Menu>
    </>
  );
}
