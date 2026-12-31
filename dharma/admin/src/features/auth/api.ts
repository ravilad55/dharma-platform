import { apiClient } from "@/api/client";

import { getDeviceId } from "./deviceId";
import type { AuthSession, CurrentUser, OtpChallenge } from "./types";

/**
 * Repository for `/api/v1/auth` on Dharma.Admin.Api. That API sends a code only to existing ADMIN or
 * POOJA_SHOP accounts, to active members of a food business and to accounts linked to a Pandit, never registers anyone, and issues
 * admin-audience tokens.
 */
export const authApi = {
  async requestOtp(phoneNumber: string): Promise<OtpChallenge> {
    const response = await apiClient.post<OtpChallenge>("/auth/request-otp", {
      phoneNumber,
      deviceId: getDeviceId(),
    });
    return response.data;
  },

  async verifyOtp(input: {
    challengeId: string;
    phoneNumber: string;
    otp: string;
  }): Promise<AuthSession> {
    const response = await apiClient.post<AuthSession>("/auth/verify-otp", {
      ...input,
      deviceId: getDeviceId(),
      displayName: null,
    });
    return response.data;
  },

  async getCurrentUser(): Promise<CurrentUser> {
    const response = await apiClient.get<CurrentUser>("/auth/me");
    return response.data;
  },

  /**
   * Whether the signed-in user is an active member of a food business. `/auth/me` belongs to the portal
   * roles and refuses food partners, so their access is read from the partner API.
   */
  async hasFoodMembership(): Promise<boolean> {
    const response = await apiClient.get<unknown[]>("/partner/food/businesses");
    return response.data.length > 0;
  },

  /** Whether an administrator linked this account to a Pandit. Read from the partner API like the above. */
  async hasPanditMembership(): Promise<boolean> {
    const response = await apiClient.get<unknown[]>("/partner/pandits");
    return response.data.length > 0;
  },

  async logout(sessionId: string): Promise<void> {
    await apiClient.post("/auth/logout", { sessionId, allSessions: false });
  },
};
