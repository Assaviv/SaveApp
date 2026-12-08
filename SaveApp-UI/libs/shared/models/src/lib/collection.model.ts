import { CollectionKind } from './api.generated';

/** Generated from `contracts/schemas/collection.yaml`. Set by the server: each user has exactly one INBOX, pinned first, which can't be deleted. */
export { CollectionKind };

/** A collection as the UI shows it. */
export interface Collection {
  id: string;
  title: string;
  description: string;
  emoji: string;
  backgroundColor?: string;
  kind?: CollectionKind;
}
