import { AxiosError } from "axios";

export interface ApiProblemDetails {
  type?: string;
  title?: string;
  status?: number;
  detail?: string;
  instance?: string;
  code?: string;
  retryAfter?: number;
  items?: unknown;
}

/** A product that an order could not get, as POST /orders names it. */
export interface ProblemItem {
  productId: string;
  requestedQuantity: number;
  availableQuantity: number;
}

export function getErrorStatus(error: unknown): number | undefined {
  if (error && typeof error === "object" && "isAxiosError" in error) {
    return (error as AxiosError<ApiProblemDetails>).response?.status;
  }
  return undefined;
}

/** The server's own code for the problem. Undefined if there was no answer, or if it came from something else. */
export function getErrorCode(error: unknown): string | undefined {
  if (error && typeof error === "object" && "isAxiosError" in error) {
    const code = (error as AxiosError<ApiProblemDetails>).response?.data?.code;
    return typeof code === "string" && code ? code : undefined;
  }
  return undefined;
}

export function getProblemItems(error: unknown): ProblemItem[] {
  const items = error && typeof error === "object" && "isAxiosError" in error ? (error as AxiosError<ApiProblemDetails>).response?.data?.items : undefined;
  if (!Array.isArray(items)) return [];
  return items.filter((item): item is ProblemItem => typeof item?.productId === "string" && typeof item.availableQuantity === "number");
}

export function getErrorMessage(
  error: unknown,
  defaultMessage = "An unexpected error occurred. Please try again."
): string {
  if (error && typeof error === "object" && "isAxiosError" in error) {
    const axiosError = error as AxiosError<ApiProblemDetails>;
    const data = axiosError.response?.data;

    // Server failure details are internal; never show them to customers.
    if ((axiosError.response?.status ?? 0) >= 500) {
      return defaultMessage;
    }

    if (data?.title) {
      return data.title;
    }
    if (data?.detail) {
      return data.detail;
    }
    if (axiosError.response?.status === 429) {
      return "Too many requests. Please wait before trying again.";
    }
    if (axiosError.response?.status === 401) {
      return "The verification code is invalid or expired.";
    }
    if (axiosError.response?.status === 400) {
      return "Please check the entered details and try again.";
    }
    if (axiosError.message === "Network Error" || axiosError.code === "ERR_NETWORK") {
      return "Unable to connect to Dharma server. Please check your network connection.";
    }
  }

  if (error instanceof Error && error.message) {
    return error.message;
  }

  return defaultMessage;
}
