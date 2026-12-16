import "@testing-library/jest-dom/vitest";
import { cleanup, configure } from "@testing-library/react";
import { afterEach } from "vitest";

import { clearSessionTokens } from "@/features/auth/session";

// The longest that findBy… and waitFor wait; they still end as soon as the condition holds. On a busy
// machine a whole MUI page in jsdom takes longer to render than the default of 1 s. The measurements are
// in docs/architecture/27-shop-management.md §9.4.
configure({ asyncUtilTimeout: 5_000 });

afterEach(() => {
  cleanup();
  clearSessionTokens();
});
