import Button from "@mui/material/Button";
import Chip from "@mui/material/Chip";
import { getContrastRatio, ThemeProvider } from "@mui/material/styles";
import { render, screen } from "@testing-library/react";

import { theme } from "./theme";
import { colors } from "./tokens";

/** WCAG 2.2 AA for text below 24 px, or below 18.7 px when bold. */
const smallTextContrast = 4.5;

/** The text colour that the browser would use for an element, after every theme override. */
function textColour(element: HTMLElement): string {
  return getComputedStyle(element).color;
}

describe("theme", () => {
  it.each(["default", "primary", "success", "warning", "error"] as const)(
    "shows the text of an outlined %s chip with enough contrast on cards and on the page",
    (color) => {
      render(
        <ThemeProvider theme={theme}>
          <Chip size="small" variant="outlined" color={color} label="Status" />
        </ThemeProvider>,
      );
      const text = textColour(screen.getByText("Status").closest<HTMLElement>(".MuiChip-root")!);
      expect(getContrastRatio(text, colors.white)).toBeGreaterThanOrEqual(smallTextContrast);
      expect(getContrastRatio(text, colors.warmCream)).toBeGreaterThanOrEqual(smallTextContrast);
    },
  );

  it.each(["primary", "success", "error"] as const)(
    "shows the text of an outlined %s button with enough contrast",
    (color) => {
      render(
        <ThemeProvider theme={theme}>
          <Button size="small" variant="outlined" color={color}>
            Approve
          </Button>
        </ThemeProvider>,
      );
      const text = textColour(screen.getByRole("button", { name: "Approve" }));
      expect(getContrastRatio(text, colors.white)).toBeGreaterThanOrEqual(smallTextContrast);
    },
  );

  it("keeps the colours of the design system", () => {
    expect(colors.green).toBe("#3F8F4F");
    expect(theme.palette.success.main).toBe(colors.green);
    expect(theme.palette.primary.main).toBe(colors.primary);
    expect(theme.palette.error.main).toBe(colors.error);
  });
});
