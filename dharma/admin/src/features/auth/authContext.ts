import { createContext, useContext } from "react";

import type { PortalRole } from "./roles";
import type { AuthSession, CurrentUser } from "./types";

export type AuthStatus = "anonymous" | "authenticated";

export interface AuthContextValue {
  status: AuthStatus;
  user: CurrentUser | null;
  roles: PortalRole[];
  /**
   * The user was an active member of at least one food business when they signed in. Not a role: which
   * businesses and what the user may do there comes from the partner API on every request.
   */
  isFoodPartner?: boolean;
  /** The account was linked to a Pandit when the user signed in. Not a role either. */
  isPanditPartner?: boolean;
  /** Why the last session ended, when it was not the user's choice. */
  signOutReason: "expired" | null;
  /** Stores the tokens, confirms the access with the server and rejects other accounts. */
  completeSignIn: (session: AuthSession) => Promise<void>;
  signOut: () => Promise<void>;
}

export const AuthContext = createContext<AuthContextValue | null>(null);

export function useAuth(): AuthContextValue {
  const value = useContext(AuthContext);
  if (!value) throw new Error("useAuth must be used inside <AuthProvider>.");
  return value;
}

export class PortalAccessDeniedError extends Error {
  constructor() {
    super("This account does not have access to the Dharma admin portal.");
    this.name = "PortalAccessDeniedError";
  }
}
