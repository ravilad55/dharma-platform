const storageKey = "dharma.admin.device-id";

let memoryDeviceId: string | null = null;

/**
 * Per-browser identifier required by the OTP and refresh endpoints. It is not a secret; it only
 * lets the server rate-limit and audit per device.
 */
export function getDeviceId(): string {
  try {
    const existing = window.localStorage.getItem(storageKey);
    if (existing) return existing;
    const created = crypto.randomUUID();
    window.localStorage.setItem(storageKey, created);
    return created;
  } catch {
    memoryDeviceId ??= crypto.randomUUID();
    return memoryDeviceId;
  }
}
