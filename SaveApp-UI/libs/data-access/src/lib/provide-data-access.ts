import { makeEnvironmentProviders } from "@angular/core";
import { DATA_ACCESS_CONFIG, DataAccessConfig, DataAccessOptions, DEFAULT_SYNC_CONFIG, SYNC_CONFIG } from "./config";
import { CollectionsApi, REMOTE_COLLECTIONS_API } from "./collections-api";
import { DexieCollectionsDB } from "./dexie-collections-db";
import { CollectionsDB } from "./collections-db";

export function provideDataAccess(config: DataAccessConfig, sync: DataAccessOptions = {}) {
  return makeEnvironmentProviders([
    { provide: DATA_ACCESS_CONFIG, useValue: config },
    { provide: SYNC_CONFIG, useValue: { ...DEFAULT_SYNC_CONFIG, ...sync } },
    { provide: REMOTE_COLLECTIONS_API, useExisting: CollectionsDB },
    { provide: CollectionsApi, useExisting: DexieCollectionsDB },
  ]);
}
