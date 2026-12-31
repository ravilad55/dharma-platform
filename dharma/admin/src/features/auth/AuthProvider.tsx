import { useQueryClient } from "@tanstack/react-query";
import { type ReactNode, useCallback, useEffect, useMemo, useState } from "react";

import { normalizeApiError } from "@/api/errors";

import { authApi } from "./api";
import { AuthContext, type AuthContextValue, PortalAccessDeniedError } from "./authContext";
import { getPortalRoles, type PortalRole } from "./roles";
import {
  clearSessionTokens,
  getSessionTokens,
  onSessionExpired,
  setSessionTokens,
} from "./session";
import type { AuthSession, CurrentUser } from "./types";

interface SignedInState {
  user: CurrentUser;
  roles: PortalRole[];
  isFoodPartner: boolean;
  isPanditPartner: boolean;
}

/**
 * What the server grants this session. The server, not the sign-in response, decides which portal roles
 * it carries. `/auth/me` answers 403 to an account without one, which may still be a food partner or a Pandit.
 */
async function readAccess(session: AuthSession): Promise<SignedInState> {
  const portalUser = async () => {
    try {
      return await authApi.getCurrentUser();
    } catch (error) {
      if (normalizeApiError(error).status === 403) return null;
      throw error;
    }
  };
  const [me, food, pandit] = await Promise.allSettled([
    portalUser(),
    (async () => authApi.hasFoodMembership())(),
    (async () => authApi.hasPanditMembership())(),
  ]);
  if (me.status === "rejected") throw me.reason;

  const roles = me.value ? getPortalRoles(me.value) : [];
  const isFoodPartner = food.status === "fulfilled" && food.value;
  const isPanditPartner = pandit.status === "fulfilled" && pandit.value;
  if (roles.length === 0 && !isFoodPartner && !isPanditPartner) {
    // Refused by /auth/me and unknown to us whether a partner: say that it failed, not "no access".
    if (!me.value && food.status === "rejected") throw food.reason;
    if (!me.value && pandit.status === "rejected") throw pandit.reason;
    await authApi.logout(session.sessionId).catch(() => undefined);
    throw new PortalAccessDeniedError();
  }
  return { user: me.value ?? session.user, roles, isFoodPartner, isPanditPartner };
}

export function AuthProvider({ children }: { children: ReactNode }) {
  const queryClient = useQueryClient();
  const [signedIn, setSignedIn] = useState<SignedInState | null>(null);
  const [signOutReason, setSignOutReason] = useState<"expired" | null>(null);

  const resetLocalState = useCallback(() => {
    clearSessionTokens();
    queryClient.clear();
    setSignedIn(null);
  }, [queryClient]);

  useEffect(
    () =>
      onSessionExpired(() => {
        resetLocalState();
        setSignOutReason("expired");
      }),
    [resetLocalState],
  );

  const completeSignIn = useCallback(
    async (session: AuthSession) => {
      setSessionTokens(session);
      try {
        const access = await readAccess(session);
        setSignOutReason(null);
        setSignedIn(access);
      } catch (error) {
        resetLocalState();
        throw error;
      }
    },
    [resetLocalState],
  );

  const signOut = useCallback(async () => {
    const tokens = getSessionTokens();
    if (tokens) await authApi.logout(tokens.sessionId).catch(() => undefined);
    setSignOutReason(null);
    resetLocalState();
  }, [resetLocalState]);

  const value = useMemo<AuthContextValue>(
    () => ({
      status: signedIn ? "authenticated" : "anonymous",
      user: signedIn?.user ?? null,
      roles: signedIn?.roles ?? [],
      isFoodPartner: signedIn?.isFoodPartner ?? false,
      isPanditPartner: signedIn?.isPanditPartner ?? false,
      signOutReason,
      completeSignIn,
      signOut,
    }),
    [signedIn, signOutReason, completeSignIn, signOut],
  );

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
}
