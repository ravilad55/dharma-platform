import "@fontsource/inter/400.css";
import "@fontsource/inter/500.css";
import "@fontsource/inter/600.css";
import "@fontsource/inter/700.css";
import { createTheme } from "@mui/material/styles";

import { colors } from "./tokens";

export const theme = createTheme({
  spacing: 8,
  shape: { borderRadius: 12 },
  palette: {
    mode: "light",
    primary: { main: colors.primary, dark: colors.primaryHover, contrastText: colors.white },
    secondary: { main: colors.saffron, dark: colors.saffronDark, contrastText: colors.text },
    success: { main: colors.green },
    error: { main: colors.error },
    text: { primary: colors.text, secondary: colors.textMuted },
    divider: colors.border,
    background: { default: colors.warmCream, paper: colors.white },
  },
  typography: {
    fontFamily: '"Inter", "Segoe UI", Roboto, "Helvetica Neue", Arial, sans-serif',
    h1: { fontSize: "1.75rem", fontWeight: 700 },
    h2: { fontSize: "1.375rem", fontWeight: 700 },
    h3: { fontSize: "1.125rem", fontWeight: 600 },
    button: { textTransform: "none", fontWeight: 600 },
  },
  components: {
    MuiButton: {
      defaultProps: { disableElevation: true },
      styleOverrides: { root: { minHeight: 44, borderRadius: 12, paddingInline: 20 } },
    },
    MuiCard: {
      defaultProps: { elevation: 0 },
      styleOverrides: {
        root: {
          borderRadius: 16,
          border: `1px solid ${colors.border}`,
          boxShadow: "0 1px 3px rgba(41, 37, 36, 0.05)",
        },
      },
    },
    MuiAppBar: {
      defaultProps: { elevation: 0, color: "inherit" },
      styleOverrides: {
        root: { backgroundColor: colors.white, borderBottom: `1px solid ${colors.border}` },
      },
    },
    MuiDrawer: {
      styleOverrides: { paper: { borderRight: `1px solid ${colors.border}` } },
    },
    MuiListItemButton: {
      styleOverrides: {
        root: {
          minHeight: 44,
          borderRadius: 12,
          "&.Mui-selected": { backgroundColor: colors.primaryLight, color: colors.primary },
          "&.Mui-selected .MuiListItemIcon-root": { color: colors.primary },
        },
      },
    },
    MuiTableCell: {
      styleOverrides: { head: { fontWeight: 600, color: colors.textMuted } },
    },
    MuiTextField: { defaultProps: { fullWidth: true } },
  },
});
