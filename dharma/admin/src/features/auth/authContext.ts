import { createContext, useContext } from "react";

import type { PortalRole } from "./roles";
import type { AuthSession, CurrentUser } from "./types";

export type AuthStatus = "anonymous" | "authenticated";

export interface AuthContextValue {
  status: AuthStatus;
  user: CurrentUser | null;
  roles: PortalRole[];
  /** Why the last session ended, when it was not the user's choice. */
  signOutReason: "expired" | null;
  /** Stores the tokens, confirms the role with the server and rejects non-portal accounts. */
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
