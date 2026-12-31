import type { QueuedChange } from './dexie-collections-db';

/**
 * Upper bound for one server call during sync. A request that never settles (e.g. the app was frozen
 * in the background mid-request) would otherwise keep a sync pass running forever, and every later
 * change would sit in the outbox until the app restarts. Apply it with rxjs `timeout(...)`.
 */
export const SYNC_REQUEST_TIMEOUT_MS = 30_000;

/** Short, loggable description: HttpErrorResponse carries status/url, other errors just a message. */
export function describeError(e: unknown): string {
  const err = e as { status?: number; url?: string; message?: string } | undefined;
  return err?.status !== undefined ? `HTTP ${err.status} ${err.url ?? ''}`.trim() : String(err?.message ?? e);
}

/** 4xx answers that a later try can fix: signed out, no access yet, timeout, too many requests. */
const RETRYABLE_4XX = [401, 403, 408, 429];

/**
 * True when the server refused this change and always will (e.g. 404: another device deleted the card), so retrying
 * only blocks the outbox. Never for a create: the queued change can be the only copy, and the API answers no 404 to one.
 */
export function isPermanentFailure(kind: QueuedChange['kind'], e: unknown): boolean {
  if (kind === 'createCard' || kind === 'insertCollection') return false;
  const status = (e as { status?: number } | undefined)?.status ?? 0; // timeouts and network errors have none, or 0
  return status >= 400 && status < 500 && !RETRYABLE_4XX.includes(status);
}

/**
 * Runs one sync pass under a Web Lock named after the local database, so only one tab syncs it at a time:
 * tabs share the IndexedDB outbox, and a second tab replaying changes the first already sent could undo
 * newer ones (e.g. re-create a card deleted since). A tab that waits reads the outbox only once it gets the lock.
 * Runs `pass` directly where the Web Locks API is missing (Jest/jsdom, old browsers).
 */
export function withSyncLock<T>(dbName: string, pass: () => Promise<T>): Promise<T> {
  const locks = globalThis.navigator?.locks;
  return locks ? locks.request(`save-app-sync:${dbName}`, pass) : pass();
}
