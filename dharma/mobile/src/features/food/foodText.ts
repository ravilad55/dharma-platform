import type { FoodAddOnGroup, FoodAvailability, FoodDish, FoodKind, FoodOpening, FoodOutlet, FoodOutletDetails, FoodPeriod } from "../../api/food";
import { formatMinor } from "../../utils/money";

export type Tone = "yes" | "no" | "ask";
export type StateText = { text: string; tone: Tone };

export const kindText = (kind: FoodKind) => (kind === "cloud_kitchen" ? "Cloud kitchen" : "Restaurant");

/** Exactly what the server says, without its reason. An unknown value never sounds available. */
export function takeawayText(state: FoodAvailability): StateText {
  switch (state) {
    case "available": return { text: "Takeaway available", tone: "yes" };
    case "not_offered": return { text: "Takeaway not available", tone: "no" };
    case "closed": return { text: "Takeaway closed now", tone: "no" };
    case "sold_out": return { text: "All dishes currently sold out", tone: "no" };
    default: return { text: "Takeaway temporarily unavailable", tone: "no" };
  }
}

/** Only "available" for a known PIN code may say that an outlet delivers there. */
export function deliveryText(state: FoodAvailability, pin: string | null): StateText {
  switch (state) {
    case "available": return pin ? { text: `Delivers to ${pin}`, tone: "yes" } : { text: "Add your PIN code to check delivery", tone: "ask" };
    case "pin_required": return { text: "Add your PIN code to check delivery", tone: "ask" };
    case "pin_not_served": return { text: pin ? `Does not deliver to ${pin}` : "Does not deliver to this PIN code", tone: "no" };
    case "not_offered": return { text: "Delivery not available", tone: "no" };
    case "closed": return { text: "Delivery closed now", tone: "no" };
    case "sold_out": return { text: "All dishes currently sold out", tone: "no" };
    default: return { text: "Delivery temporarily unavailable", tone: "no" };
  }
}

/** The short form for a card: nothing about services that the outlet does not have, and nothing twice. */
export function cardServices(outlet: FoodOutlet, pin: string | null): StateText[] {
  const { delivery, takeaway } = outlet;
  const offered = [delivery !== "not_offered" ? "delivery" : null, takeaway !== "not_offered" ? "takeaway" : null].filter(Boolean);
  if (offered.length === 0) return [outlet.services.dineIn ? { text: "Dine-in only", tone: "yes" } : { text: "Temporarily unavailable", tone: "no" }];
  const states = [delivery, takeaway].filter((state) => state !== "not_offered");
  // The line above already says that it is closed.
  if (states.every((state) => state === "closed")) return [{ text: `Offers ${offered.join(" and ")}`, tone: "ask" }];
  if (states.every((state) => state === "sold_out")) return [{ text: "All dishes currently sold out", tone: "no" }];
  if (states.length === 2 && states.every((state) => state === "not_taking_orders")) return [{ text: "Temporarily unavailable", tone: "no" }];
  return [delivery !== "not_offered" ? deliveryText(delivery, pin) : null, takeaway !== "not_offered" ? takeawayText(takeaway) : null].filter((line): line is StateText => line !== null);
}

const dayNames = ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"];
const monthNames = ["January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December"];
const DAY = 86_400_000;

/** 24-hour "22:30" as "10:30 pm". */
export function clockText(time: string): string {
  const [hour, minute] = time.split(":").map(Number);
  return `${hour % 12 || 12}:${String(minute).padStart(2, "0")} ${hour < 12 ? "am" : "pm"}`;
}

/** Date and time as written, which is the outlet's local time, whatever the time zone of the phone is. */
function localTime(text: string) {
  const match = /^(\d{4})-(\d{2})-(\d{2})T(\d{2}:\d{2})(?::\d{2}(?:\.\d+)?)?(Z|[+-]\d{2}:\d{2})$/.exec(text);
  if (!match) return null;
  const [, year, month, date, time, zone] = match;
  const offset = zone === "Z" ? 0 : (zone.startsWith("-") ? -1 : 1) * (Number(zone.slice(1, 3)) * 60 + Number(zone.slice(4))) * 60_000;
  return { day: Date.UTC(Number(year), Number(month) - 1, Number(date)), time: clockText(time), offset };
}

const dateText = (day: number) => `${new Date(day).getUTCDate()} ${monthNames[new Date(day).getUTCMonth()]}`;

function dayAndTime(text: string, now: number): { days: number; time: string; day: string } | null {
  const at = localTime(text);
  if (!at) return null;
  const today = Math.floor((now + at.offset) / DAY) * DAY;
  const days = Math.round((at.day - today) / DAY);
  return { days, time: at.time, day: days === 0 ? "today" : days === 1 ? "tomorrow" : days > 1 && days < 7 ? dayNames[new Date(at.day).getUTCDay()] : dateText(at.day) };
}

/** For example "Open now · until 10:00 pm" or "Closed · opens tomorrow at 9:00 am". */
export function openingText(opening: FoodOpening, now = Date.now()): StateText {
  if (opening.isOpen === null) return { text: "Opening hours not given", tone: "ask" };
  const next = opening.isOpen ? opening.closesAt : opening.opensAt;
  const at = next ? dayAndTime(next, now) : null;
  if (opening.isOpen) return { text: !at ? "Open now" : at.days === 0 ? `Open now · until ${at.time}` : `Open now · until ${at.day}, ${at.time}`, tone: "yes" };
  return { text: at ? `Closed · opens ${at.day} at ${at.time}` : "Currently closed", tone: "no" };
}

export function closureText(closure: NonNullable<FoodOutletDetails["closure"]>, now = Date.now()): string | null {
  const from = dayAndTime(closure.from, now);
  const until = dayAndTime(closure.until, now);
  if (!from || !until) return null;
  const end = `${until.day}, ${until.time}`;
  return Date.parse(closure.from) <= now ? `Closed until ${end}` : `Closed from ${from.day}, ${from.time}, until ${end}`;
}

/** Every day of the week, from Monday on. */
export function weekText(hours: FoodPeriod[]): { day: string; text: string }[] {
  return [1, 2, 3, 4, 5, 6, 0].map((index) => {
    const periods = hours.filter((period) => period.day === dayNames[index].toLowerCase());
    return { day: dayNames[index], text: periods.length ? periods.map((period) => `${clockText(period.opensAt)} – ${clockText(period.closesAt)}`).join(", ") : "Closed" };
  });
}

/** "₹90", or "From ₹120" if the sizes differ. Sold-out sizes count only if all are. */
export function dishPriceText(dish: FoodDish, currency: string): string | null {
  if (dish.sizes.length === 0) return dish.priceMinor === null ? null : formatMinor(dish.priceMinor, currency);
  const available = dish.sizes.filter((size) => !size.isSoldOut);
  const prices = (available.length ? available : dish.sizes).map((size) => size.priceMinor);
  const lowest = Math.min(...prices);
  return `${prices.some((price) => price !== lowest) ? "From " : ""}${formatMinor(lowest, currency)}`;
}

export const addOnPriceText = (priceMinor: number, currency: string) => (priceMinor === 0 ? "Free" : `+ ${formatMinor(priceMinor, currency)}`);

export function groupRuleText({ minChoices: min, maxChoices: max }: Pick<FoodAddOnGroup, "minChoices" | "maxChoices">): string {
  if (min === 0) return `Optional · choose up to ${max}`;
  return `Required · choose ${min === max ? min : `${min} to ${max}`}`;
}
