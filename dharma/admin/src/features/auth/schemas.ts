import { z } from "zod";

/** Mirrors the server rule in PhoneNumber.TryCreate: "+" followed by 7–15 digits. */
export const phoneSchema = z.object({
  phoneNumber: z
    .string()
    .transform((value) => value.replace(/[\s-]/g, ""))
    .pipe(
      z
        .string()
        .min(1, "Enter your phone number.")
        .regex(
          /^\+\d{7,15}$/,
          "Enter the number in international format, for example +919876543210.",
        ),
    ),
});

export const otpSchema = z.object({
  otp: z
    .string()
    .trim()
    .regex(/^\d{6}$/, "Enter the 6-digit code."),
});

export type PhoneFormInput = z.input<typeof phoneSchema>;
export type PhoneFormValues = z.output<typeof phoneSchema>;
export type OtpFormValues = z.infer<typeof otpSchema>;
