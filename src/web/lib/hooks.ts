"use client";
import { useCallback, useEffect, useRef, useState } from "react";
import { ApiError, api } from "./api";

export type Loaded<T> = { data?: T; error?: ApiError; loading: boolean; reload: () => Promise<void>; set: (data: T) => void };

const asError = (e: unknown) => (e instanceof ApiError ? e : new ApiError("Something went wrong. Try again in a moment.", -1));

/** Loads a GET path. A null path loads nothing. Old data stays on screen while a new page or filter loads. */
export function useData<T>(path: string | null): Loaded<T> {
  const [state, setState] = useState<{ path: string | null; data?: T; error?: ApiError }>({ path: null });
  const latest = useRef(path);
  const load = useCallback(async (wanted: string) => {
    try {
      const data = await api.get<T>(wanted);
      if (latest.current === wanted) setState({ path: wanted, data });
    } catch (e) {
      if (latest.current === wanted) setState((old) => ({ path: wanted, data: old.path === wanted ? old.data : undefined, error: asError(e) }));
    }
  }, []);
  useEffect(() => {
    latest.current = path;
    if (path) void load(path);
  }, [path, load]);
  const reload = useCallback(async () => { if (latest.current) await load(latest.current); }, [load]);
  const set = useCallback((data: T) => setState({ path: latest.current, data }), []);
  return { data: state.data, error: state.path === path ? state.error : undefined, loading: path !== null && state.path !== path, reload, set };
}

export type Action = { run: () => Promise<boolean>; submit: (e: { preventDefault(): void }) => void; busy: boolean; error?: string; fields: Record<string, string>; clear: () => void };

/** Runs one save at a time. Field errors go beside their field; anything else is in `error`. */
export function useAction(work: () => Promise<unknown>): Action {
  const [state, setState] = useState<{ busy: boolean; error?: string; fields: Record<string, string> }>({ busy: false, fields: {} });
  const running = useRef(false);
  const run = async () => {
    if (running.current) return false;
    running.current = true;
    setState({ busy: true, fields: {} });
    try {
      await work();
      setState({ busy: false, fields: {} });
      return true;
    } catch (e) {
      const error = asError(e);
      const fields = error.fields;
      setState({ busy: false, fields, error: Object.keys(fields).length ? undefined : error.message });
      return false;
    } finally {
      running.current = false;
    }
  };
  return { ...state, run, submit: (e) => { e.preventDefault(); void run(); }, clear: () => setState({ busy: false, fields: {} }) };
}

/** Throw from a save to show a message beside a field without asking the API. */
export const wrong = (fields: Record<string, string>) => new ApiError(Object.values(fields)[0], 400, fields);

export function useDebounced<T>(value: T, ms = 250): T {
  const [settled, setSettled] = useState(value);
  useEffect(() => {
    const timer = setTimeout(() => setSettled(value), ms);
    return () => clearTimeout(timer);
  }, [value, ms]);
  return settled;
}

let wantedTitle = "";
/** Names the browser tab. Next can write its default title after a redirect, so ours is put back when that happens. */
export function useTitle(title: string | undefined) {
  useEffect(() => {
    if (!title) return;
    wantedTitle = `${title} | India HCM`;
    const apply = () => { if (document.title !== wantedTitle) document.title = wantedTitle; };
    apply();
    const watcher = new MutationObserver(apply);
    watcher.observe(document.head, { childList: true, subtree: true, characterData: true });
    return () => watcher.disconnect();
  }, [title]);
}
