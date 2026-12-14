/** `PagedResult<T>` returned by paginated Dharma endpoints. */
export interface PagedResult<T> {
  items: T[];
  page: number;
  pageSize: number;
  totalCount: number;
}
