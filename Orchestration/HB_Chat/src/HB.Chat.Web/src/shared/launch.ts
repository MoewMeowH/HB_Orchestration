import { errorText, post } from "./api";

/** 이 PC의 프로그램으로 연다: 방이 일하는 폴더 · 등록된 원래 폴더 · 터미널 · 파일 위치 · Rider. */
export const launch = (room: string, what: "work" | "root" | "terminal" | "file" | "rider", path = "", line?: number | null) =>
  void post(room, "Launch", { what, path, line: line ? String(line) : "" }).catch((e: unknown) => alert(`열지 못했어요 — ${errorText(e)}`));

export const copyText = (text: string) => void navigator.clipboard.writeText(text).catch(() => alert("복사하지 못했어요."));
