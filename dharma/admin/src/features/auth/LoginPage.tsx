import { zodResolver } from "@hookform/resolvers/zod";
import Alert from "@mui/material/Alert";
import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import Card from "@mui/material/Card";
import CardContent from "@mui/material/CardContent";
import Stack from "@mui/material/Stack";
import Typography from "@mui/material/Typography";
import { useMutation } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { useForm } from "react-hook-form";
import { Navigate, useLocation, useNavigate } from "react-router";

import { getErrorMessage } from "@/api/errors";
import { FormTextField } from "@/components/FormTextField";

import { authApi } from "./api";
import { PortalAccessDeniedError, useAuth } from "./authContext";
import {
  type OtpFormValues,
  otpSchema,
  type PhoneFormInput,
  type PhoneFormValues,
  phoneSchema,
} from "./schemas";
import type { OtpChallenge } from "./types";

interface PendingChallenge extends OtpChallenge {
  phoneNumber: string;
}

/** Whole seconds until `isoTime`, re-rendering once a second while a deadline is pending. */
function useSecondsUntil(isoTime: string | undefined): number {
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    if (!isoTime) return;
    const timer = window.setInterval(() => setNow(Date.now()), 1000);
    return () => window.clearInterval(timer);
  }, [isoTime]);
  return isoTime ? Math.max(0, Math.ceil((Date.parse(isoTime) - now) / 1000)) : 0;
}

export function LoginPage() {
  const { status, signOutReason, completeSignIn } = useAuth();
  const navigate = useNavigate();
  const location = useLocation();
  const [challenge, setChallenge] = useState<PendingChallenge | null>(null);
  const resendInSeconds = useSecondsUntil(challenge?.resendAvailableAtUtc);

  const phoneForm = useForm<PhoneFormInput, unknown, PhoneFormValues>({
    resolver: zodResolver(phoneSchema),
    defaultValues: { phoneNumber: "" },
  });
  const otpForm = useForm<OtpFormValues>({
    resolver: zodResolver(otpSchema),
    defaultValues: { otp: "" },
  });

  // Move focus to the code field when the second step appears, so keyboard and screen reader users
  // land where they need to type.
  const challengeId = challenge?.challengeId;
  useEffect(() => {
    if (challengeId) otpForm.setFocus("otp");
  }, [challengeId, otpForm]);

  const requestOtp = useMutation({
    mutationFn: (phoneNumber: string) => authApi.requestOtp(phoneNumber),
    onSuccess: (result, phoneNumber) => {
      setChallenge({ ...result, phoneNumber });
      otpForm.reset({ otp: "" });
    },
  });

  const verifyOtp = useMutation({
    mutationFn: async ({ otp }: OtpFormValues) => {
      if (!challenge) throw new Error("No verification code was requested.");
      const session = await authApi.verifyOtp({
        challengeId: challenge.challengeId,
        phoneNumber: challenge.phoneNumber,
        otp,
      });
      await completeSignIn(session);
    },
    onSuccess: () => {
      const from = (location.state as { from?: string } | null)?.from;
      void navigate(from && from !== "/login" ? from : "/", { replace: true });
    },
    onError: (error) => {
      if (error instanceof PortalAccessDeniedError) {
        setChallenge(null);
        otpForm.reset({ otp: "" });
      }
    },
  });

  if (status === "authenticated" && !verifyOtp.isPending) return <Navigate to="/" replace />;

  const verifyError = verifyOtp.error;
  const accessDenied = verifyError instanceof PortalAccessDeniedError;

  return (
    <Box
      component="main"
      sx={{
        minHeight: "100vh",
        display: "grid",
        placeItems: "center",
        p: 2,
        bgcolor: "background.default",
      }}
    >
      <Card sx={{ width: "100%", maxWidth: 440 }}>
        <CardContent sx={{ p: { xs: 3, sm: 4 } }}>
          <Typography variant="overline" color="primary" sx={{ fontWeight: 700, letterSpacing: 2 }}>
            Dharma
          </Typography>
          <Typography variant="h1" sx={{ mb: 1 }}>
            Admin sign in
          </Typography>
          <Typography color="text.secondary" sx={{ mb: 3 }}>
            {challenge
              ? `Enter the 6-digit code sent to ${challenge.maskedPhone}.`
              : "Sign in with the phone number registered for your admin or partner account."}
          </Typography>

          <Stack spacing={2}>
            {signOutReason === "expired" && !challenge && !requestOtp.isError && !accessDenied ? (
              <Alert severity="info" role="status">
                Your session has ended. Please sign in again.
              </Alert>
            ) : null}
            {accessDenied ? <Alert severity="error">{verifyError.message}</Alert> : null}

            {!challenge ? (
              <Box
                component="form"
                noValidate
                aria-label="Request verification code"
                onSubmit={phoneForm.handleSubmit((values) => requestOtp.mutate(values.phoneNumber))}
              >
                <Stack spacing={2}>
                  {requestOtp.isError ? (
                    <Alert severity="error">
                      {getErrorMessage(
                        requestOtp.error,
                        "We could not send a verification code. Please try again.",
                      )}
                    </Alert>
                  ) : null}
                  <FormTextField
                    control={phoneForm.control}
                    name="phoneNumber"
                    label="Phone number"
                    type="tel"
                    autoComplete="tel"
                    placeholder="+919876543210"
                    required
                  />
                  <Button
                    type="submit"
                    variant="contained"
                    size="large"
                    disabled={requestOtp.isPending}
                  >
                    {requestOtp.isPending ? "Sending code…" : "Send verification code"}
                  </Button>
                </Stack>
              </Box>
            ) : (
              <Box
                component="form"
                noValidate
                aria-label="Verify code"
                onSubmit={otpForm.handleSubmit((values) => verifyOtp.mutate(values))}
              >
                <Stack spacing={2}>
                  {verifyError && !accessDenied ? (
                    <Alert severity="error">
                      {getErrorMessage(
                        verifyError,
                        "We could not verify the code. Please try again.",
                      )}
                    </Alert>
                  ) : null}
                  {requestOtp.isError ? (
                    <Alert severity="error">
                      {getErrorMessage(
                        requestOtp.error,
                        "We could not send a new code. Please try again.",
                      )}
                    </Alert>
                  ) : null}
                  <FormTextField
                    control={otpForm.control}
                    name="otp"
                    label="Verification code"
                    autoComplete="one-time-code"
                    required
                    slotProps={{ htmlInput: { inputMode: "numeric", maxLength: 6 } }}
                  />
                  <Button
                    type="submit"
                    variant="contained"
                    size="large"
                    disabled={verifyOtp.isPending}
                  >
                    {verifyOtp.isPending ? "Verifying…" : "Verify and sign in"}
                  </Button>
                  <Stack
                    direction="row"
                    spacing={1}
                    sx={{ justifyContent: "space-between", flexWrap: "wrap" }}
                  >
                    <Button
                      variant="text"
                      onClick={() => {
                        setChallenge(null);
                        requestOtp.reset();
                        verifyOtp.reset();
                      }}
                    >
                      Use a different number
                    </Button>
                    <Button
                      variant="text"
                      disabled={resendInSeconds > 0 || requestOtp.isPending}
                      onClick={() => {
                        verifyOtp.reset();
                        requestOtp.mutate(challenge.phoneNumber);
                      }}
                    >
                      {resendInSeconds > 0 ? `Resend code in ${resendInSeconds}s` : "Resend code"}
                    </Button>
                  </Stack>
                </Stack>
              </Box>
            )}
          </Stack>
        </CardContent>
      </Card>
    </Box>
  );
}
