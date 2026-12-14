import Box from "@mui/material/Box";
import Card from "@mui/material/Card";
import CardContent from "@mui/material/CardContent";
import Typography from "@mui/material/Typography";
import type { ReactNode } from "react";

interface StatCardProps {
  label: string;
  icon: ReactNode;
  /** Formatted value, or null when no data source exists. A missing value is never shown as 0. */
  value: string | null;
  caption?: string;
}

export function StatCard({ label, icon, value, caption }: StatCardProps) {
  const labelId = `stat-${label.replace(/\W+/g, "-").toLowerCase()}`;
  return (
    <Card component="section" aria-labelledby={labelId} sx={{ height: "100%" }}>
      <CardContent>
        <Box sx={{ display: "flex", alignItems: "center", gap: 1.5, mb: 1.5 }}>
          <Box
            aria-hidden
            sx={{
              display: "grid",
              placeItems: "center",
              width: 40,
              height: 40,
              borderRadius: "12px",
              bgcolor: "background.default",
              color: "primary.main",
            }}
          >
            {icon}
          </Box>
          <Typography id={labelId} variant="body2" color="text.secondary" sx={{ fontWeight: 600 }}>
            {label}
          </Typography>
        </Box>
        <Typography
          variant="h2"
          component="p"
          color={value === null ? "text.secondary" : "text.primary"}
        >
          {value ?? "Not available"}
        </Typography>
        {caption ? (
          <Typography variant="body2" color="text.secondary" sx={{ mt: 0.5 }}>
            {caption}
          </Typography>
        ) : null}
      </CardContent>
    </Card>
  );
}
