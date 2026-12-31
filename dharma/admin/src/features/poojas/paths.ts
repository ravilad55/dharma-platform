export const poojasPath = "/poojas";
export const newPoojaPath = `${poojasPath}/new`;
export const poojaPath = (id: string) => `${poojasPath}/${encodeURIComponent(id)}`;
export const editPoojaPath = (id: string) => `${poojaPath(id)}/edit`;
export const poojaCategoriesPath = "/pooja-categories";
