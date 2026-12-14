import type { AuthSession } from "./types";

/**
 * Token holder for the signed-in admin. Tokens are kept in memory only: nothing is written to
 * localStorage or sessionStorage, so a script injected into the page cannot read a stored refresh
 * token. The trade-off is that reloading the page requires signing in again.
 */
export interface SessionTokens {
  accessToken: string;
  refreshToken: string;
  sessionId: string;
}

type Listener = () => void;

let current: SessionTokens | null = null;
const listeners = new Set<Listener>();

export function getSessionTokens(): SessionTokens | null {
  return current;
}

export function setSessionTokens(
  session: Pick<AuthSession, "accessToken" | "refreshToken" | "sessionId">,
) {
  current = {
    accessToken: session.accessToken,
    refreshToken: session.refreshToken,
    sessionId: session.sessionId,
  };
}

export function clearSessionTokens() {
  current = null;
}

/** Subscribes to forced sign-outs (refresh failed or the session was revoked server-side). */
export function onSessionExpired(listener: Listener): () => void {
  listeners.add(listener);
  return () => listeners.delete(listener);
}

export function notifySessionExpired() {
  clearSessionTokens();
  listeners.forEach((listener) => listener());
}
