import type { MouseEvent } from "react";

/** 데스크톱 미니 창 (?view=mini) — 방 하나의 대화와 입력칸만. 주소에서 빠지면 데스크톱이 화면을 다시 연다. */
export const mini = new URLSearchParams(location.search).get("view") === "mini";

/** 폰 입구로 연 화면인가 — 서버가 첫 문서에 표시한다. 폰에서 막힌 기능은 보이지 않게 한다. */
export const phone = "remote" in document.documentElement.dataset;

/** 폰 화면의 앱 이름 — 한 폰에 이은 PC끼리 갈리게 PC 이름을 붙인다. */
export const appName = phone ? `HB Chat · ${document.documentElement.dataset.remote}` : "HB Chat";

/** 폰의 첫 화면(/)은 방 목록이다. */
export const newRoomPage = phone ? "/#new" : "/";

export const roomPage = (id: string) => `/Room/${encodeURIComponent(id)}${mini ? "?view=mini" : ""}`;

/** 화면 안에서 옮겨 간다 (다시 불러오지 않고). */
export type Go = (url: string) => void;

/** 링크를 그냥 눌렀을 때만 안에서 옮긴다 — 새 탭 · 새 창으로 열기는 브라우저 그대로. */
export const inApp = (go: Go) => (e: MouseEvent<HTMLAnchorElement>) => {
  if (e.button !== 0 || e.ctrlKey || e.metaKey || e.shiftKey || e.altKey) return;
  e.preventDefault();
  go(e.currentTarget.getAttribute("href")!);
};
