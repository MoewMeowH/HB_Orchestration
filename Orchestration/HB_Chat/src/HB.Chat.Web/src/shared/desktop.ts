import { useSyncExternalStore } from "react";
import { mini } from "./nav";

/** 데스크톱 미니 창과 주고받는 길. 브라우저에서 미니 주소를 바로 열었으면 null. */
interface Host { postMessage(message: unknown): void; addEventListener(type: "message", listener: (e: MessageEvent) => void): void }
const host = mini ? (window as { chrome?: { webview?: Host } }).chrome?.webview : undefined;

let pinned: string | null | undefined; // 고정한 방, null이면 자동, undefined면 아직 못 들음
const listeners = new Set<() => void>();
// 창은 문서가 다 읽히면 바로 알린다 — 화면을 그리기 전에 듣기 시작해야 놓치지 않는다
host?.addEventListener("message", ({ data }: MessageEvent<{ type?: unknown; roomId?: unknown } | null>) => {
  if (data?.type !== "pinned" || (data.roomId !== null && typeof data.roomId !== "string")) return;
  pinned = data.roomId;
  listeners.forEach((f) => f());
});

export const desktop = host ? {
  openMain: () => host.postMessage({ type: "open-main" }),
  /** 방을 고정한다. null이면 자동 — 갈 방은 창이 고른다. */
  pin: (roomId: string | null) => host.postMessage({ type: "pin-room", roomId }),
} : null;

export const usePinned = () => useSyncExternalStore((f) => { listeners.add(f); return () => { listeners.delete(f); }; }, () => pinned);
