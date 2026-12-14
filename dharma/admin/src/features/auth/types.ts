/** Contracts of the existing Identity API (backend/src/Identity/Application/AuthContracts.cs). */

export interface OtpChallenge {
  challengeId: string;
  maskedPhone: string;
  expiresAtUtc: string;
  resendAvailableAtUtc: string;
}

/**
 * `GET /api/v1/auth/me`. `roles` lists every role the server assigns the user (from the database).
 * `scope` is a legacy single code (the most privileged role) and is not used for authorization here.
 */
export interface CurrentUser {
  id: string;
  displayName: string | null;
  scope: string;
  roles: string[];
  sessionId: string;
}

export interface AuthSession {
  user: CurrentUser;
  accessToken: string;
  accessTokenExpiresAtUtc: string;
  refreshToken: string;
  refreshTokenExpiresAtUtc: string;
  sessionId: string;
  tokenType: "Bearer";
}
