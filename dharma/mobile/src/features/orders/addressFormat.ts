import type { CustomerAddress } from "../../api/addresses";
import { formatCountry } from "./orderFormat";

export type AddressLinesSource = Pick<
  CustomerAddress,
  "contactName" | "contactPhone" | "addressLine1" | "addressLine2" | "city" | "state" | "postalCode" | "country"
>;

const join = (parts: (string | null | undefined)[], separator: string) => parts.map((part) => part?.trim()).filter(Boolean).join(separator);

/** The lines of a delivery address: name, street, place with PIN code, phone. Empty fields are left out; the country only appears if it is not India. */
export function buildAddressLines(address: AddressLinesSource): string[] {
  const country = formatCountry(address.country);
  return [
    address.contactName.trim(),
    join([address.addressLine1, address.addressLine2], ", "),
    join([join([address.city, address.state], ", "), address.postalCode], " "),
    country === "India" ? "" : country,
    address.contactPhone.trim(),
  ].filter(Boolean);
}
