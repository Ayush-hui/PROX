import { createContext, useContext } from 'react';
import type { BackendStatus, ProxUpdateAction } from './desktopBackendBridge';

export type DesktopBackend = {
  status?: BackendStatus;
  sending: boolean;
  command: (action: 'start' | 'quit') => Promise<void>;
  updateCommand: (action: ProxUpdateAction, version?: string) => Promise<BackendStatus>;
  changeBuild: (
    action: 'install' | 'restore',
    version: string | undefined
  ) => Promise<BackendStatus>;
};

export const DesktopBackendContext = createContext<DesktopBackend | null>(null);

export function useDesktopBackend() {
  return useContext(DesktopBackendContext);
}
