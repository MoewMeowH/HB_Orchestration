import type { QuickDeletedJson, RoomRow, WorkFoldersJson } from "../api-types";
import { errorText, post, roomJson } from "../shared/api";
import { copyText } from "../shared/launch";

/** 목록 맨 위에 고정 · 해제. 못 바꾸면 알린다. */
export const pinRoom = (r: RoomRow, on: boolean, onDone: () => void) =>
  post(r.id, "Pin", { on: String(on) }).then(onDone, (e: unknown) => alert(`고정을 바꾸지 못했어요 — ${errorText(e)}`));

/** 갈래 방을 만들고 그 id를 준다. 그만두면 null. */
export async function forkRoom(id: string, talk: string): Promise<string | null> {
  if (!confirm(`${talk}를 이어받는 갈래 방을 만들까요?\n새 방에 첫 말을 보낼 때 그때까지의 이 방 대화를 복사해요. 그 전에 이 방에서 더 나눈 대화도 들어가요.`)) return null;
  return ((await (await post(id, "Fork", {})).json()) as { id: string }).id;
}

/** 휴지통에 넣었으면 true. 그만두면 false. */
export async function trashRoom(id: string, name: string): Promise<boolean> {
  if (!confirm(`${name}을 휴지통에 넣을까요?\n30일 뒤 지워요. 그 전에는 되살릴 수 있고, 세션 기록은 남아요.`)) return false;
  await post(id, "Trash", {});
  return true;
}

/** 빠른 질문을 목록에 보이는 방으로. */
export const keepQuick = (id: string, onDone: () => void) =>
  void post(id, "QuickKeep", {}).then(onDone, (e: unknown) => alert(`방으로 만들지 못했어요 — ${errorText(e)}`));

/** 빠른 질문을 바로 지운다 (휴지통을 거치지 않는다). */
export function deleteQuick(id: string, onDone: () => void) {
  if (!confirm("이 빠른 질문을 지울까요?\n대화와 그림, Claude 세션 기록까지 바로 지워요. 되살릴 수 없어요.")) return;
  void post(id, "QuickDelete", {}).then(async (res) => {
    const { left } = (await res.json()) as QuickDeletedJson;
    if (left.length > 0) alert(`빠른 질문은 지웠지만 Claude 세션 기록 일부가 남았어요. 다른 프로그램이 쓰고 있을 수 있어요. 아래 자리에서 직접 지워 주세요.\n${left.join("\n")}`);
    onDone();
  }).catch((e: unknown) => alert(errorText(e)));
}

/** 폴더 경로를 클립보드에 — 방이 일하는 폴더(work) 또는 등록된 원래 폴더(root). */
export const copyFolder = (id: string, which: keyof WorkFoldersJson) =>
  void roomJson<WorkFoldersJson>(id, "WorkFoldersJson").then((f) => (f[which] ? copyText(f[which]) : alert("작업 폴더를 찾지 못했어요. 설정의 등록이 지워졌는지 보세요.")), (e: unknown) => alert(`경로를 받지 못했어요 — ${errorText(e)}`));
