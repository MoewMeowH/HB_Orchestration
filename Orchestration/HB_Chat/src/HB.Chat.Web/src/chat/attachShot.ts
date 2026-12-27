import type { AttachedJson } from "../api-types";
import { errorText, roomJson } from "../shared/api";
import { changeDraft, countUpload } from "./draft";

/** 데스크톱이 화면을 찍어 이 방에 올리고 열었으면(?shot=이름) 입력칸에 붙인다. 주소에서 빼서 새로고침해도 다시 붙지 않는다. */
export function attachShot(room: string) {
  const url = new URL(location.href);
  const name = url.searchParams.get("shot");
  if (!name) return;
  url.searchParams.delete("shot");
  history.replaceState(history.state, "", url);
  countUpload(room, 1); // 붙기 전에 보내지 않게
  roomJson<AttachedJson>(room, `AttachedJson&name=${encodeURIComponent(name)}`)
    .then((a) => changeDraft(room, (d) => ({ attached: [...d.attached, a] })), (e: unknown) => alert(`찍은 그림을 붙이지 못했어요 — ${errorText(e)}`))
    .finally(() => countUpload(room, -1));
}
