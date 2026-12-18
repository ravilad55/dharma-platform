import { AxiosError, AxiosHeaders, type AxiosResponse } from "axios";

import { problem } from "@/features/catalog/testData";

export { problem };

/** A problem with a trace id, as a 5xx answer carries it. */
export function problemWithTrace(status: number, code: string | undefined, traceId: string) {
  const config = { headers: new AxiosHeaders() };
  const response = {
    status,
    data: { code, traceId, detail: "System.InvalidOperationException at Dharma.Secret" },
    headers: {},
    config,
    statusText: "",
  } as AxiosResponse;
  return new AxiosError("Request failed", "ERR_BAD_RESPONSE", config, {}, response);
}

/** No answer at all: the connection failed. */
export function networkFailure() {
  return new AxiosError(
    "Network Error",
    AxiosError.ERR_NETWORK,
    { headers: new AxiosHeaders() },
    {},
  );
}

/** No answer within the client's time limit. */
export function timeoutFailure() {
  return new AxiosError(
    "timeout of 30000ms exceeded",
    AxiosError.ECONNABORTED,
    { headers: new AxiosHeaders() },
    {},
  );
}
