import { CollectionKind } from "..";

export type KeyValue = {
  key?: string;
  value?: string;
};

/** A collection without its cards. Cards are read per collection (`cards$(id)`). */
export type CollectionMetadata = {
  id: string;
  title: string;
  description: string;
  emoji: string;
  kind?: CollectionKind;
  /** Server row version, sent by the backend. */
  version?: number;
};
