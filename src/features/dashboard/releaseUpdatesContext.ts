import { createContext, useContext } from 'react';
import type { ReleaseCheck } from './desktopBackendBridge';

export const proxReleasePage = 'https://github.com/Ayush-hui/PROX/releases/tag/';

type ProductRelease = {
  current?: string | null;
  available: string;
  state: ReleaseCheck;
  check: () => Promise<unknown>;
};

type ReleaseUpdates = {
  prox: ProductRelease;
  backend: ProductRelease;
};

export const ReleaseUpdatesContext = createContext<ReleaseUpdates | null>(null);

export function useReleaseUpdates() {
  const updates = useContext(ReleaseUpdatesContext);
  if (!updates) throw new Error('The release updates provider is unavailable.');
  return updates;
}
