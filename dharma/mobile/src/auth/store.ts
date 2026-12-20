import { create } from "zustand";

import api, { abandonRenewal, clearAccessToken, renewSession, setAccessToken } from "../api/client";
import {
  clearRefreshMaterial,
  readOnboardingCompleted,
  readRefreshMaterial,
  writeOnboardingCompleted,
  writeRefreshMaterial,
} from "./storage";
import type { AuthSession, AuthUser, OtpRequestResult } from "./types";
import { deviceId } from "./device";
import { setSessionExpiredHandler } from "./sessionEvents";

/**
 * - bootstrapping: the stored session is being restored for the first time since the app started.
 * - sessionPending: there is a stored session, but the server could not be asked about it. It is tried again.
 * - authenticated: stays so if a later renewal fails for lack of an answer; the request that needed it fails and can be repeated.
 * - unauthenticated: there is no session, the customer logged out, or the server has ended it.
 */
type AuthStatus = "bootstrapping" | "sessionPending" | "unauthenticated" | "authenticated";

type AuthState = {
  status: AuthStatus;
  user: AuthUser | null;
  challenge: OtpRequestResult | null;
  phoneNumber: string;
  onboardingCompleted: boolean;
  /** Restores the stored session. Also repeats it while it is pending. Never rejects. */
  bootstrap: () => Promise<void>;
  setOnboardingCompleted: (completed: boolean) => Promise<void>;
  requestOtp: (phoneNumber: string, deviceId?: string) => Promise<OtpRequestResult>;
  verifyOtp: (otp: string, deviceId?: string, displayName?: string) => Promise<void>;
  resendOtp: () => Promise<OtpRequestResult>;
  logout: () => Promise<void>;
  reset: () => void;
};

function applySession(session: AuthSession) {
  abandonRenewal();
  setAccessToken(session.accessToken);
  void writeRefreshMaterial(session.refreshToken, session.sessionId);
  void writeOnboardingCompleted(true);
  return { status: "authenticated" as const, user: session.user, onboardingCompleted: true };
}

export const useAuthStore = create<AuthState>((set, get) => ({
  status: "bootstrapping",
  user: null,
  challenge: null,
  phoneNumber: "",
  onboardingCompleted: false,
  bootstrap: async () => {
    const onboardingCompleted = await readOnboardingCompleted().catch(() => false);
    // First, because the end of a session is announced by the renewal itself, and the start page then needs to know where to go.
    set({ onboardingCompleted });

    const result = await renewSession();
    if (result.kind === "ended") {
      set({ status: "unauthenticated", user: null });
      return;
    }
    if (result.kind === "unavailable") {
      // Only a customer who is still waiting for the session. Someone may have logged out or in meanwhile.
      if (get().status === "bootstrapping") set({ status: "sessionPending" });
      return;
    }

    const { user } = result.session;
    void writeOnboardingCompleted(true).catch(() => undefined);
    set({ status: "authenticated", user, onboardingCompleted: true });
    try {
      const currentUser = await api.get<AuthUser>("/auth/me");
      if (get().user === user) set({ user: currentUser.data });
    } catch {
      // The renewal has already said who the customer is. If the session was ended meanwhile, the client has announced it.
    }
  },
  setOnboardingCompleted: async (completed: boolean) => {
    await writeOnboardingCompleted(completed);
    set({ onboardingCompleted: completed });
  },
  requestOtp: async (phoneNumber, requestedDeviceId = deviceId) => {
    const response = await api.post<OtpRequestResult>("/auth/request-otp", {
      phoneNumber,
      deviceId: requestedDeviceId,
    });
    set({ challenge: response.data, phoneNumber });
    return response.data;
  },
  verifyOtp: async (otp, requestedDeviceId = deviceId, displayName) => {
    const { challenge, phoneNumber } = get();
    if (!challenge) throw new Error("OTP challenge is missing.");
    const response = await api.post<AuthSession>("/auth/verify-otp", {
      challengeId: challenge.challengeId,
      phoneNumber,
      otp,
      deviceId: requestedDeviceId,
      displayName,
    });
    set({ ...applySession(response.data), challenge: null });
  },
  resendOtp: async () => {
    const { phoneNumber } = get();
    if (!phoneNumber) throw new Error("Phone number is missing.");
    const response = await api.post<OtpRequestResult>("/auth/request-otp", {
      phoneNumber,
      deviceId,
    });
    set({ challenge: response.data });
    return response.data;
  },
  logout: async () => {
    try {
      // Without the id the server ends no session, and the refresh token would stay valid. While the session is pending only the stored id is known.
      const sessionId = get().user?.sessionId ?? (await readRefreshMaterial())?.sessionId;
      await api.post("/auth/logout", { sessionId, allSessions: false });
    } catch {
      // Ignore network failure during logout
    } finally {
      abandonRenewal();
      clearAccessToken();
      await clearRefreshMaterial();
      set({ status: "unauthenticated", user: null, challenge: null, phoneNumber: "" });
    }
  },
  reset: () => {
    clearAccessToken();
    set({ status: "unauthenticated", user: null, challenge: null, phoneNumber: "" });
  },
}));

setSessionExpiredHandler(() => {
  clearAccessToken();
  void clearRefreshMaterial();
  useAuthStore.setState({ status: "unauthenticated", user: null, challenge: null, phoneNumber: "" });
});
