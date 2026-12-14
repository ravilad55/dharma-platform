import { z } from "zod";

const envSchema = z.object({
  VITE_API_BASE_URL: z
    .string()
    .trim()
    .min(1)
    .refine((value) => value.startsWith("/") || /^https?:\/\//.test(value), {
      message: "VITE_API_BASE_URL must be a relative path or an http(s) URL.",
    })
    .default("/api/v1"),
});

const parsed = envSchema.safeParse(import.meta.env);
if (!parsed.success) {
  throw new Error(
    `Invalid admin portal configuration: ${parsed.error.issues[0]?.message ?? "unknown"}`,
  );
}

export const env = {
  apiBaseUrl: parsed.data.VITE_API_BASE_URL.replace(/\/+$/, ""),
} as const;
