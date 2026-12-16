import { act, renderHook } from "@testing-library/react";

import { useDebouncedValue } from "./useDebouncedValue";

describe("useDebouncedValue", () => {
  beforeEach(() => {
    vi.useFakeTimers();
  });
  afterEach(() => {
    vi.useRealTimers();
  });

  it("gives only the last value, once it has stopped changing for the delay", () => {
    const { result, rerender } = renderHook(({ value }) => useDebouncedValue(value, 300), {
      initialProps: { value: "" },
    });
    const wait = (ms: number) =>
      act(() => {
        vi.advanceTimersByTime(ms);
      });
    // Typing "R", "Ra", "Rav" is one search after the pause, not three.
    for (const value of ["R", "Ra", "Rav"]) {
      rerender({ value });
      wait(299);
      expect(result.current).toBe("");
    }
    wait(1);
    expect(result.current).toBe("Rav");
  });
});
