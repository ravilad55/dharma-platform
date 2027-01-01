export const panditsPath = "/pandits";
export const panditPath = (id: string) => `${panditsPath}/${encodeURIComponent(id)}`;
export const panditAvailabilityPath = (id: string) => `${panditPath(id)}/availability`;
export const ownPanditPath = "/partner/pandit";
