import { components, TombstoneKind } from './api.generated';

type Schemas = components['schemas'];

export { TombstoneKind };

export type KeyValue = {
  key?: string;
  value?: string;
};

/** A collection without its cards, as the API and the local store hold it. Cards are read per collection (`cards$(id)`). Fields the server sets are optional, since local rows exist before their first sync. */
export type CollectionMetadata = Pick<Schemas['CollectionMetadataResponse'], 'id' | 'title' | 'description' | 'emoji'> &
  Partial<Pick<Schemas['CollectionMetadataResponse'], 'kind' | 'version' | 'ordinal'>>;

/** One page of `GET api/Sync/changes`. Send `version` as the next `since` and repeat while `hasMore`. */
export type ChangesResponse = Schemas['ChangesResponse'];
/** A card in a changes page: flat, with the collection it is in now. */
export type ChangedCard = Schemas['CardResponse'];
/** A deleted row. `collectionId` is set for cards only. */
export type DeletedRow = Schemas['DeletedResponse'];
export type SuggestRequest = Schemas['SuggestRequest'];
export type SuggestCollectionContext = Schemas['SuggestCollectionContext'];
export type SuggestResponse = Schemas['SuggestResponse'];
