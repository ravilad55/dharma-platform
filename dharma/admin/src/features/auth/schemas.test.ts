import { otpSchema, phoneSchema } from "./schemas";

describe("phoneSchema", () => {
  it("normalises spaces and hyphens like the server", () => {
    expect(phoneSchema.parse({ phoneNumber: "+91 98765-43210" })).toEqual({
      phoneNumber: "+919876543210",
    });
  });

  it.each(["", "9876543210", "+91", "+91abc4567890", "+1234567890123456"])(
    "rejects %s",
    (phoneNumber) => {
      expect(phoneSchema.safeParse({ phoneNumber }).success).toBe(false);
    },
  );
});

describe("otpSchema", () => {
  it("accepts exactly six digits", () => {
    expect(otpSchema.safeParse({ otp: "123456" }).success).toBe(true);
    expect(otpSchema.safeParse({ otp: "12345" }).success).toBe(false);
    expect(otpSchema.safeParse({ otp: "12345a" }).success).toBe(false);
  });
});
