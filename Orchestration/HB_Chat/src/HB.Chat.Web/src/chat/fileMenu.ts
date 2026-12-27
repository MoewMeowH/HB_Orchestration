import { use, type MouseEvent } from "react";
import { MenuContext, type MenuItems } from "../shared/ContextMenu";
import { copyText, launch } from "../shared/launch";
import { phone } from "../shared/nav";
import { InsertContext } from "./insert";

export interface FileTarget {
  path: string; line?: number | null;
  /** 곁칸에서 보기. 이미 보고 있거나 볼 수 없으면 없음. */
  view?: () => void;
  /** 작업 폴더에 없는 파일(지웠거나 폴더 밖) — 열 수 없고 경로만 쓴다. */
  gone?: boolean;
  /** 맨 앞에 더할 항목. */
  before?: MenuItems;
}

/** 파일 이름의 우클릭 메뉴. */
export function useFileMenu(room: string) {
  const { open, rider } = use(MenuContext);
  const insert = use(InsertContext);
  return (e: MouseEvent, { path, line, view, gone, before = [] }: FileTarget) => open(e, [
    ...before, "-",
    view && { name: "곁칸에서 보기", run: view },
    !phone && rider && !gone && { name: line ? `Rider에서 열기 (${line}줄)` : "Rider에서 열기", run: () => launch(room, "rider", path, line) },
    !phone && !gone && { name: "파일 위치 열기", run: () => launch(room, "file", path) },
    "-",
    { name: "경로 복사", run: () => copyText(path) },
    { name: "입력칸에 넣기", run: () => insert(`\`${path}${line ? `:${line}` : ""}\``) },
  ]);
}
