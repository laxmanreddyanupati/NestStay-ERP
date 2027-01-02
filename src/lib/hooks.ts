import { useCallback, useEffect, useRef, useState } from "react";
import { fetchBlob, get } from "./api";

export type Resource<T> = { data?: T; error: string; loading: boolean; reload: () => void };

// Loads once for each path. Earlier data stays on screen while a reload runs.
// "known" is an answer that already came with something else. It is used until a reload.
export function useResource<T>(path: string | null, known?: T | null): Resource<T> {
  const [state, setState] = useState<{ path: string | null; data?: T; error: string; loading: boolean }>({ path, data: known ?? undefined, error: "", loading: !!path && !known }), has = useRef(!!known);
  const [attempt, setAttempt] = useState(0);
  useEffect(() => {
    if (!path) { setState({ path, error: "", loading: false }); return; }
    if (has.current && !attempt) return;
    let live = true;
    setState((s) => ({ ...s, path, error: "", loading: true }));
    get<T>(path).then((data) => { if (live) setState({ path, data, error: "", loading: false }); })
      .catch((e: Error) => { if (live) setState((s) => ({ ...s, error: e.message, loading: false })); });
    return () => { live = false; };
  }, [path, attempt]);
  return { data: state.data, error: state.error, loading: state.loading || state.path !== path, reload: useCallback(() => setAttempt((n) => n + 1), []) };
}

export function useDebounced<T>(value: T, delay = 250) {
  const [settled, setSettled] = useState(value);
  useEffect(() => { const timer = setTimeout(() => setSettled(value), delay); return () => clearTimeout(timer); }, [value, delay]);
  return settled;
}

// Refreshes when someone returns to the tab after a while. There is no timer, so an idle tab makes no requests.
export function useRefreshOnReturn(refresh: () => void, after = 60_000) {
  const latest = useRef(refresh);
  latest.current = refresh;
  useEffect(() => {
    let left = 0;
    const change = () => {
      if (document.hidden) left = Date.now();
      else if (left && Date.now() - left > after) latest.current();
    };
    document.addEventListener("visibilitychange", change);
    return () => document.removeEventListener("visibilitychange", change);
  }, [after]);
}

// An image that needs the user's token to load.
export function usePrivateImage(path: string | null) {
  const [url, setUrl] = useState<string>();
  useEffect(() => {
    setUrl(undefined);
    if (!path) return;
    let live = true, made = "";
    fetchBlob(path).then((blob) => { if (live) setUrl((made = URL.createObjectURL(blob))); }).catch(() => {});
    return () => { live = false; if (made) URL.revokeObjectURL(made); };
  }, [path]);
  return url;
}

// Reloads when something elsewhere was saved, but not on first display.
export function useReloadOn(revision: unknown, reload: () => void) {
  const seen = useRef(revision);
  useEffect(() => {
    if (seen.current === revision) return;
    seen.current = revision;
    reload();
  }, [revision, reload]);
}
