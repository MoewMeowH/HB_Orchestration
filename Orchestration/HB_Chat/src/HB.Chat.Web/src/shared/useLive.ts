import { useEffect, useEffectEvent, useState } from "react";
import type { LiveEvent } from "../api-types";
import { loginNeeded } from "./api";
import { phone } from "./nav";

export type Connection = "connecting" | "open" | "lost";

/**
 * SSE 하나에 붙는다 (탭마다 하나만 — 브라우저는 한 서버에 6개까지만 붙는다). 방 SSE는 방 목록 신호(rooms)도 같이 싣는다.
 * 끊기면 브라우저가 스스로 다시 붙고, 브라우저가 포기한 경우(200이 아닌 답)만 여기서 다시 연다.
 * 끊긴 채 가려졌던 화면이 다시 보이면 브라우저가 쉬는 몇 초를 기다리지 않고 여기서 바로 붙는다.
 * 폰은 화면이 가려지면 놓는다: 붙어 있으면 PC가 보고 있는 줄 알고 급한 알림을 늦추고, 오래 꺼진 사이 조용히 끊긴 것도 모른다.
 */
export function useLive(url: string | null, onEvent: (ev: LiveEvent) => void): Connection {
  const [state, setState] = useState<Connection>("connecting");
  const handle = useEffectEvent(onEvent);
  useEffect(() => {
    if (url === null) return; // 아직 붙을 때가 아니다
    setState("connecting"); // 주소가 바뀌면 앞 연결의 '끊김'을 물려받지 않는다
    let source: EventSource | undefined;
    let timer: ReturnType<typeof setTimeout> | undefined;
    let shownAt = 0;
    const open = () => {
      if (phone && document.hidden) return; // 보이면 그때 붙는다
      const live = source = new EventSource(url);
      live.onopen = () => setState("open");
      live.onmessage = (m: MessageEvent<string>) => handle(JSON.parse(m.data) as LiveEvent);
      live.onerror = () => {
        setState("lost");
        if (live.readyState === EventSource.CLOSED) dispatchEvent(new Event(loginNeeded)); // 거절한 까닭(401)은 여기서 알 수 없다
        // 폰은 켠 직후 망이 늦게 이어져 첫 시도가 떨어진다 — 브라우저에 맡기면 3초를 쉬므로, 잠깐은 여기서 촘촘히 다시 연다
        const waking = Date.now() - shownAt < 10_000;
        if (!waking && live.readyState !== EventSource.CLOSED) return;
        live.close();
        timer = setTimeout(open, waking ? 500 : 3000);
      };
    };
    open();
    const onVisible = () => {
      if (document.hidden) {
        if (phone) { clearTimeout(timer); source?.close(); }
        return;
      }
      shownAt = Date.now();
      if (source?.readyState === EventSource.OPEN) return;
      clearTimeout(timer);
      source?.close();
      open();
    };
    document.addEventListener("visibilitychange", onVisible);
    return () => {
      document.removeEventListener("visibilitychange", onVisible);
      clearTimeout(timer);
      source?.close();
    };
  }, [url]);
  return state;
}

/** 창 너비 조건 (예: "(max-width: 760px)"). */
export function useMedia(query: string): boolean {
  const [match, setMatch] = useState(() => matchMedia(query).matches);
  useEffect(() => {
    const media = matchMedia(query);
    const change = () => setMatch(media.matches);
    change();
    media.addEventListener("change", change);
    return () => media.removeEventListener("change", change);
  }, [query]);
  return match;
}
