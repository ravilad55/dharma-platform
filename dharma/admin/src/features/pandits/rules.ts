import { z } from "zod";

import { getErrorCode } from "@/api/errors";
import { decisionSchema, isOutcomeUnknown } from "@/features/food/rules";

import type {
  CheckResult,
  PanditProfileInput,
  PanditQuery,
  ProviderStatus,
  VerificationCheck,
  VerificationStatus,
} from "./types";
import { checkLabels, providerStatusLabels, verificationStatusLabels } from "./labels";

/** No answer arrived, or the server does not know whether the change was saved. */
export function isPanditOutcomeUnknown(error: unknown): boolean {
  return isOutcomeUnknown(error) || getErrorCode(error) === "pandit_outcome_unknown";
}

/** Client-side copies of the server's input rules (PanditInput). The server checks everything again. */
const text = (label: string, max: number) =>
  z.string().trim().min(1, `${label} is required.`).max(max, `Use ${max} characters or fewer.`);

/** Languages as people type them, separated by commas. */
export function parseLanguages(value: string): string[] {
  return value
    .split(",")
    .map((language) => language.trim())
    .filter(Boolean);
}

export const profileSchema = z.object({
  legalName: text("Legal name", 200),
  displayName: text("Display name", 200),
  description: z.string().trim().max(2000, "Use 2000 characters or fewer."),
  experienceYears: z
    .string()
    .trim()
    .refine(
      (value) => /^\d{1,2}$/.test(value) && Number(value) <= 80,
      "Enter whole years from 0 to 80.",
    ),
  city: text("City", 100),
  state: text("State", 100),
  languages: z.string().superRefine((value, context) => {
    const languages = parseLanguages(value);
    const refuse = (message: string) => context.addIssue({ code: "custom", message });
    if (languages.length === 0) refuse("Enter at least one language.");
    else if (languages.length > 10) refuse("Enter at most 10 languages.");
    else if (languages.some((language) => language.length > 40))
      refuse("Use 40 characters or fewer for each language.");
    else if (languages.some((language) => language.includes("|")))
      refuse("Separate languages with commas.");
    else if (new Set(languages.map((language) => language.toLowerCase())).size < languages.length)
      refuse("Enter each language once.");
  }),
});
export type ProfileValues = z.infer<typeof profileSchema>;
export const profileFields = [
  "legalName",
  "displayName",
  "description",
  "experienceYears",
  "city",
  "state",
  "languages",
] as const satisfies readonly (keyof ProfileValues)[];

export const toProfileInput = (values: ProfileValues): PanditProfileInput => ({
  legalName: values.legalName,
  displayName: values.displayName,
  description: values.description || null,
  experienceYears: Number(values.experienceYears),
  city: values.city,
  state: values.state,
  languages: parseLanguages(values.languages),
});

export const checks = Object.keys(checkLabels) as VerificationCheck[];
export type CheckOutcomes = Partial<Record<VerificationCheck, boolean>>;

/** Only what was recorded, in the order of the list. */
export const toCheckResults = (outcomes: CheckOutcomes): CheckResult[] =>
  checks.flatMap((check) => {
    const passed = outcomes[check];
    return passed === undefined ? [] : [{ check, passed }];
  });

export const reasonSchema = decisionSchema;

const pageSizes = [20, 50, 100];
export const searchLimit = 100;

/** The list's state is kept in the page address, so that "Back" and a reload show the same list. What is not valid is ignored. */
export function readQuery(params: URLSearchParams): PanditQuery {
  const number = (name: string) => {
    const value = params.get(name) ?? "";
    return /^[1-9]\d{0,5}$/.test(value) ? Number(value) : undefined;
  };
  const code = <T extends string>(name: string, labels: Record<T, string>): T | "" => {
    const value = params.get(name) ?? "";
    return Object.hasOwn(labels, value) ? (value as T) : "";
  };
  const pageSize = number("pageSize");
  return {
    search: (params.get("search") ?? "").trim().slice(0, searchLimit),
    providerStatus: code<ProviderStatus>("status", providerStatusLabels),
    verificationStatus: code<VerificationStatus>("verification", verificationStatusLabels),
    page: number("page") ?? 1,
    pageSize: pageSize && pageSizes.includes(pageSize) ? pageSize : 20,
  };
}

export function writeQuery(query: PanditQuery): URLSearchParams {
  const params = new URLSearchParams();
  if (query.search) params.set("search", query.search);
  if (query.providerStatus) params.set("status", query.providerStatus);
  if (query.verificationStatus) params.set("verification", query.verificationStatus);
  if (query.page > 1) params.set("page", String(query.page));
  if (query.pageSize !== 20) params.set("pageSize", String(query.pageSize));
  return params;
}
export { pageSizes };
