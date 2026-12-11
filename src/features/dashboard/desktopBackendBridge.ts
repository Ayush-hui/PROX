type BackendPhase =
  | 'starting'
  | 'ready'
  | 'downloading'
  | 'restarting'
  | 'updated'
  | 'restored'
  | 'recovered'
  | 'failed'
  | 'offline'
  | 'stopping'
  | 'stop-timed-out'
  | 'stopped';

export type ReleaseCheck = {
  lastChecked?: string | null;
  latest?: string | null;
  checking: boolean;
  failed: boolean;
};

type ProxUpdateStatus = {
  current: string;
  canInstall: boolean;
  phase: 'idle' | 'downloading' | 'restarting' | 'failed' | 'recovered';
  error: string | null;
};

export type BackendStatus = {
  phase: BackendPhase;
  version: string | null;
  canRestore: boolean;
  error: string | null;
  running: boolean;
  available: boolean;
  lifecycleError: string | null;
  setupComplete: boolean;
  updates?: { prox: ReleaseCheck; backend: ReleaseCheck; application: ProxUpdateStatus };
};

type WebView = Pick<EventTarget, 'addEventListener' | 'removeEventListener'> & {
  postMessage: (message: object) => void;
};

export type ProxUpdateAction = 'check-prox' | 'check-backend' | 'install-prox';
type Action =
  'status' | 'start' | 'quit' | 'complete-setup' | 'install' | 'restore' | ProxUpdateAction;
const channel = 'prox-backend';

export function getDesktopBridge() {
  if (typeof window === 'undefined') return;
  const host = window as Window & {
    __PROX_DESKTOP__?: boolean;
    chrome?: { webview?: WebView };
  };
  const webview = host.chrome?.webview;
  if (host.__PROX_DESKTOP__ === true && webview?.postMessage) return webview;
}

export function isManagedBackendTarget(apiBase: string) {
  if (typeof window === 'undefined') return false;
  try {
    return new URL(apiBase).href === `${window.location.origin}/`;
  } catch {
    return false;
  }
}

export function backendIsUpdating(state?: BackendStatus) {
  return state?.phase === 'downloading' || state?.phase === 'restarting';
}

export function appIsUpdating(state?: BackendStatus) {
  const phase = state?.updates?.application.phase;
  return phase === 'downloading' || phase === 'restarting';
}

export function backendIsBusy(state?: BackendStatus) {
  return (
    backendIsUpdating(state) ||
    state?.phase === 'starting' ||
    state?.phase === 'stopping' ||
    state?.phase === 'stop-timed-out'
  );
}

export function requestBackend(webview: WebView, action: Action, version?: string, key?: string) {
  const id = crypto.getRandomValues(new Uint32Array(1))[0] % 2_147_483_647 || 1;
  return new Promise<BackendStatus>((resolve, reject) => {
    const receive = (event: Event) => {
      const data = (event as MessageEvent).data;
      if (data?.channel !== channel || data.id !== id || !data.state) return;
      cleanup();
      resolve(data.state as BackendStatus);
    };
    const timeout = window.setTimeout(() => {
      cleanup();
      reject(new Error('PROX desktop did not respond.'));
    }, 3000);
    const cleanup = () => {
      window.clearTimeout(timeout);
      webview.removeEventListener('message', receive);
    };
    webview.addEventListener('message', receive);
    try {
      webview.postMessage({ channel, id, action, version, key });
    } catch (error) {
      cleanup();
      reject(error);
    }
  });
}
