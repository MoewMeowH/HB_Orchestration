/**
 * 창 전체에서 듣는 단축키는 모두 여기에. 한글 입력 중에도 되게 글자가 아니라 키 자리(code)로 본다.
 * notIn 안에서 누른 것은 안 듣고(터미널은 그 속 프로그램의 키), overDialog가 아니면 다른 창(dialog)이 떠 있을 때도 안 듣는다.
 */
export const shortcuts = {
  palette: { code: "KeyK", keys: "Ctrl+K", name: "방 · 명령 찾기", notIn: ".term-host", overDialog: false },
  rooms: { code: "KeyB", keys: "Ctrl+B", name: "방 목록 접기 · 펴기", notIn: ".term-host", overDialog: true },
  find: { code: "KeyF", keys: "Ctrl+F", name: "이 방에서 찾기", notIn: ".term-host, .find", overDialog: false }, // 띠에서 한 번 더 누르면 브라우저 찾기
} as const;
export type Shortcut = keyof typeof shortcuts;

/** 이 단축키의 키를 눌렀는가 (어디서 눌렀든). */
export const isKey = (id: Shortcut, e: KeyboardEvent) => e.code === shortcuts[id].code && e.ctrlKey && !e.shiftKey && !e.altKey && !e.metaKey;

/** 이 단축키를 들을 자리에서 눌렀는가. */
export function hears(id: Shortcut, e: KeyboardEvent) {
  const { notIn, overDialog } = shortcuts[id];
  return isKey(id, e) && (overDialog || !document.querySelector("dialog[open]")) && !(e.target instanceof Element && e.target.closest(notIn));
}
