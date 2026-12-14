import { useQueryClient } from "@tanstack/react-query";
import { type ReactNode, useCallback, useEffect, useMemo, useState } from "react";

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
        // The server, not the sign-in response, decides which role this session carries.
        const user = await authApi.getCurrentUser();
        const roles = getPortalRoles(user);
        if (roles.length === 0) {
          await authApi.logout(session.sessionId).catch(() => undefined);
          throw new PortalAccessDeniedError();
        }
        setSignOutReason(null);
        setSignedIn({ user, roles });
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
      signOutReason,
      completeSignIn,
      signOut,
    }),
    [signedIn, signOutReason, completeSignIn, signOut],
  );

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
}
