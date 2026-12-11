import { expect, test } from 'bun:test';
import {
  appIsUpdating,
  backendIsBusy,
  backendIsUpdating,
  getDesktopBridge,
  isManagedBackendTarget,
  requestBackend,
  type BackendStatus,
} from '@/features/dashboard/desktopBackendBridge';

const stopped: BackendStatus = {
  phase: 'stopped',
  running: false,
  available: false,
  canRestore: false,
  setupComplete: true,
  version: null,
  error: null,
  lifecycleError: null,
};

test('a pending stop blocks additional controls until the launcher confirms exit', () => {
  expect(backendIsBusy({ ...stopped, phase: 'stopping', running: true })).toBe(true);
  expect(backendIsBusy(stopped)).toBe(false);
  expect(backendIsUpdating({ ...stopped, phase: 'stopping', running: true })).toBe(false);
});

test('a quit timeout keeps lifecycle actions blocked until the child exits', () => {
  const waiting: BackendStatus = {
    ...stopped,
    phase: 'stop-timed-out',
    running: true,
    lifecycleError: 'CLIProxyAPI did not exit before the shutdown deadline.',
  };
  expect(backendIsBusy(waiting)).toBe(true);
  expect(backendIsUpdating(waiting)).toBe(false);
  expect(backendIsBusy(stopped)).toBe(false);
});

test('a PROX update reserves launcher controls without marking the backend as updating', () => {
  const state: BackendStatus = {
    ...stopped,
    updates: {
      prox: { checking: false, failed: false },
      backend: { checking: false, failed: false },
      application: { current: 'v0.1.1', canInstall: true, phase: 'downloading', error: null },
    },
  };
  expect(appIsUpdating(state)).toBe(true);
  expect(backendIsUpdating(state)).toBe(false);
  expect(appIsUpdating(stopped)).toBe(false);
});

test('only the embedded launcher and matching management origin enable native controls', async () => {
  const previous = Object.getOwnPropertyDescriptor(globalThis, 'window');
  const origin = 'http://127.0.0.1:8317';
  const webview = Object.assign(new EventTarget(), {
    postMessage(message: { channel: string; id: number; action: string }) {
      expect(message.action).toBe('quit');
      this.dispatchEvent(
        new MessageEvent('message', {
          data: { channel: message.channel, id: message.id + 1, state: { phase: 'stopping' } },
        })
      );
      this.dispatchEvent(
        new MessageEvent('message', {
          data: { channel: message.channel, id: message.id, state: stopped },
        })
      );
    },
  });
  const host = { location: { origin }, chrome: { webview }, setTimeout, clearTimeout };
  try {
    Object.defineProperty(globalThis, 'window', { configurable: true, value: host });
    expect(getDesktopBridge()).toBeUndefined();
    Object.assign(host, { __PROX_DESKTOP__: true });
    expect(getDesktopBridge()).toBe(webview);
    expect(isManagedBackendTarget(origin)).toBe(true);
    expect(isManagedBackendTarget('http://127.0.0.1:08317')).toBe(true);
    expect(isManagedBackendTarget('http://127.0.0.1:8318')).toBe(false);
    expect(isManagedBackendTarget('http://user@127.0.0.1:8317')).toBe(false);
    expect(isManagedBackendTarget('http://127.0.0.1:8317/other')).toBe(false);
    expect(isManagedBackendTarget('blob:http://127.0.0.1:8317/other')).toBe(false);
    expect(await requestBackend(webview, 'quit')).toEqual(stopped);
  } finally {
    if (previous) Object.defineProperty(globalThis, 'window', previous);
    else Reflect.deleteProperty(globalThis, 'window');
  }
});
