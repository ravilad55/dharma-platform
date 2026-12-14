/** Same limits as ProductImageRules on the server, which also checks the file's actual bytes. */
export const maxImageBytes = 5 * 1024 * 1024;
export const acceptedImageTypes = ["image/jpeg", "image/png", "image/webp"] as const;

/** A user-facing reason the file cannot be uploaded, or null when it may be sent. */
export function validateImageFile(file: File): string | null {
  if (file.size === 0) return "The file is empty.";
  if (file.size > maxImageBytes) return "Images can be at most 5 MB.";
  if (!(acceptedImageTypes as readonly string[]).includes(file.type)) {
    return "Use a JPEG, PNG or WebP image.";
  }
  return null;
}
