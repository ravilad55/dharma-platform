import { AxiosError, type AxiosResponse, type InternalAxiosRequestConfig } from "axios";

import { apiClient, refreshClient } from "@/api/client";

export interface SentRequest {
  method: string;
  /** Path below /api/v1. */
  path: string;
  params: Record<string, unknown>;
  body: unknown;
  ifMatch: string | undefined;
  idempotencyKey: string | undefined;
}

/** A refusal of the API, as its controllers answer it. */
export class Refusal {
  constructor(
    readonly status: number,
    readonly code?: string,
    readonly extra: object = {},
  ) {}
}

/** No answer at all. */
export const noAnswer = Symbol("no answer");

type Handler = (request: SentRequest) => unknown;
/** A route is the answer itself, or a {@link Handler} that gives it. */
export type Routes = Record<string, unknown>;

/**
 * Answers the portal's requests at the edge of axios, so that a test covers the path, the version
 * header, the body and the mapping of errors as well. Routes are "METHOD /path"; the last one given for
 * a key counts, so a test can change an answer. A request without a route fails with 500 and is listed
 * in `unexpected`.
 */
export function serveApi(routes: Routes) {
  const requests: SentRequest[] = [];
  const unexpected: string[] = [];
  const adapter = async (config: InternalAxiosRequestConfig): Promise<AxiosResponse> => {
    const request: SentRequest = {
      method: (config.method ?? "get").toUpperCase(),
      path: config.url ?? "",
      params: (config.params ?? {}) as Record<string, unknown>,
      body: typeof config.data === "string" ? JSON.parse(config.data) : config.data,
      ifMatch: config.headers.get("If-Match")?.toString(),
      idempotencyKey: config.headers.get("Idempotency-Key")?.toString(),
    };
    requests.push(request);
    const key = `${request.method} ${request.path}`;
    if (!(key in routes)) unexpected.push(key);
    const route = key in routes ? routes[key] : new Refusal(500);
    const answer: unknown = typeof route === "function" ? await (route as Handler)(request) : route;
    if (answer === noAnswer) throw new AxiosError("Network Error", "ERR_NETWORK", config, {});
    const refused = answer instanceof Refusal ? answer : null;
    const response: AxiosResponse = {
      status: refused?.status ?? 200,
      statusText: "",
      headers: {},
      config,
      data: refused ? { status: refused.status, code: refused.code, ...refused.extra } : answer,
    };
    if (refused) throw new AxiosError("refused", "ERR_BAD_REQUEST", config, {}, response);
    return response;
  };
  apiClient.defaults.adapter = adapter;
  refreshClient.defaults.adapter = adapter;
  return {
    requests,
    unexpected,
    routes,
    /** Everything that was sent to change something. */
    changes: () => requests.filter(({ method }) => method !== "GET"),
    sent: (key: string) => requests.filter(({ method, path }) => `${method} ${path}` === key),
  };
}
