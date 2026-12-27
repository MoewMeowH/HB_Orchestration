import { useSyncExternalStore } from "react";
import type { ShortcutsJson } from "../api-types";

/**
 * 창 전체에서 듣는 단축키는 모두 여기에. keys는 기본 키 — 사용자가 설정에서 바꾼 것이 먼저다 (useKeys).
 * 한글 입력 중에도 되게 글자가 아니라 키 자리(code)로 적는다. 수정 키는 Ctrl · Alt · Shift 차례.
 * notIn 안에서 누른 것은 안 듣고(터미널은 그 속 프로그램의 키), overDialog가 아니면 다른 창(dialog)이 떠 있을 때도 안 듣는다.
 */
export const shortcuts = {
  palette: { keys: "Ctrl+KeyK", name: "방 · 명령 찾기", notIn: ".term-host", overDialog: false },
  rooms: { keys: "Ctrl+KeyB", name: "방 목록 접기 · 펴기", notIn: ".term-host", overDialog: true },
  find: { keys: "Ctrl+KeyF", name: "이 방에서 찾기", notIn: ".term-host, .find", overDialog: false }, // 띠에서 한 번 더 누르면 브라우저 찾기
  waiting: { keys: "Ctrl+KeyJ", name: "나를 기다리는 방으로 가기", notIn: ".term-host", overDialog: false },
  overview: { keys: "Ctrl+Slash", name: "단축키 한눈에 보기", notIn: ".term-host", overDialog: false },
} as const;
export type Shortcut = keyof typeof shortcuts;
export const shortcutIds = Object.keys(shortcuts) as Shortcut[];

/** 다른 앱을 쓰는 중에도 데스크톱 앱이 듣는 것. 하는 일은 데스크톱의 표(MainForm의 _hotkeys)에 — 이름과 기본 키를 거기와 같게. */
export const hotkeys = {
  mini: { keys: "Ctrl+Alt+Space", name: "미니 창 열기 · 닫기" },
  quick: { keys: "Ctrl+Alt+KeyQ", name: "빠른 질문" },
  shot: { keys: "Ctrl+Alt+KeyS", name: "캡처해서 묻기" },
} as const;
export type HotkeyId = keyof typeof hotkeys;
export const hotkeyIds = Object.keys(hotkeys) as HotkeyId[];

/** 바꿀 수 없는 키 (보여 주기만). */
export const fixedKeys: { name: string; keys: string[] }[] = [
  { name: "보내기", keys: ["Enter"] },
  { name: "줄 바꾸기", keys: ["Shift+Enter"] },
  { name: "닫기 · 그만두기", keys: ["Esc"] },
  { name: "목록에서 고르기", keys: ["↑", "↓"] },
  { name: "터미널 복사 · 붙여넣기", keys: ["Ctrl+C", "Ctrl+V"] },
];

/** 지금 듣는 키. 빈 글이면 안 듣는다. */
export type Keys = Readonly<Record<Shortcut, string>>;

let saved: ShortcutsJson = { keys: {}, pausedMs: 0 };
let keys = effective(saved);
const listeners = new Set<() => void>();
const subscribe = (f: () => void) => { listeners.add(f); return () => { listeners.delete(f); }; };

function effective({ keys: mine }: ShortcutsJson): Keys {
  const taken = new Set(Object.values(mine));
  // 사용자가 정한 키와 같은 기본 키는 듣지 않는다 — 나중에 생긴 단축키의 기본 키가 겹쳐도 둘이 같이 움직이지 않게
  return Object.fromEntries(shortcutIds.map((id) => [id, mine[id] ?? (taken.has(shortcuts[id].keys) ? "" : shortcuts[id].keys)])) as Keys;
}

/** 서버에서 받은 것으로 바꾼다. 옛 서버면 칸이 없다. */
export function takeShortcuts(next: ShortcutsJson | undefined) {
  if (!next || JSON.stringify(next) === JSON.stringify(saved)) return;
  saved = next;
  keys = effective(next);
  listeners.forEach((f) => f());
}

export const useKeys = () => useSyncExternalStore(subscribe, () => keys);
/** 전역 단축키의 기본 키 — desktop.json에 적었으면 데스크톱이 알린 그것. */
export const hotkeyBase = (id: HotkeyId, { hotkeys: told }: ShortcutsJson): string => told?.find((h) => h.name === id)?.base ?? hotkeys[id].keys;
/** 전역 단축키에 정해진 키: 사용자가 바꾼 것 → 기본 키. */
export const hotkeyOf = (id: HotkeyId, json: ShortcutsJson): string => json.keys[id] ?? hotkeyBase(id, json);
/** 데스크톱 앱이 지금 듣는 전역 단축키 (없으면 빈 글)와, 정해진 키를 못 듣는 까닭. off면 듣는 데스크톱 앱이 없다. */
export function heldHotkey(id: HotkeyId, json: ShortcutsJson): { held: string; error?: string; off?: true } {
  const told = json.hotkeys?.find((h) => h.name === id);
  if (!told) return { held: "", off: true };
  return { held: told.held, error: (told.keys === hotkeyOf(id, json) && told.error) || undefined }; // 방금 바꾼 키면 까닭은 아직 앞의 키의 것
}

export const useSavedShortcuts = () => useSyncExternalStore(subscribe, () => saved);

const signs: Record<string, string> = {
  Space: "Space", Minus: "-", Equal: "=", BracketLeft: "[", BracketRight: "]", Backslash: "\\", Semicolon: ";", Quote: "'", Backquote: "`", Comma: ",", Period: ".", Slash: "/",
  NumpadAdd: "숫자판 +", NumpadSubtract: "숫자판 -", NumpadMultiply: "숫자판 *", NumpadDivide: "숫자판 /", NumpadDecimal: "숫자판 .",
};
/** 화면에 보일 글: "Ctrl+Shift+KeyB" → "Ctrl+Shift+B". */
export const keyText = (combo: string) => combo.split("+").map((k) => signs[k] ?? k.replace(/^Key|^Digit/, "").replace(/^Numpad(?=\d$)/, "숫자판 ")).join("+");
/** 안내 글 뒤에 붙일 " (Ctrl+B)". 꺼졌으면 빈 글. */
export const keyHint = (combo: string) => combo && ` (${keyText(combo)})`;

/** 누른 조합 (저장하는 모양). */
export const pressed = (e: KeyboardEvent) => `${e.ctrlKey ? "Ctrl+" : ""}${e.altKey ? "Alt+" : ""}${e.shiftKey ? "Shift+" : ""}${e.code}`;

/** 이 단축키의 키를 눌렀는가 (어디서 눌렀든). 한글 조합 중에 누르면 같은 키가 조합이 끝난 뒤 한 번 더 온다 — 그것만 듣는다. */
export const isKey = (id: Shortcut, e: KeyboardEvent) => !e.isComposing && !e.metaKey && pressed(e) === keys[id];

/** 이 단축키를 들을 자리에서 눌렀는가. */
export function hears(id: Shortcut, e: KeyboardEvent) {
  const { notIn, overDialog } = shortcuts[id];
  return isKey(id, e) && (overDialog || !document.querySelector("dialog[open]")) && !(e.target instanceof Element && e.target.closest(notIn));
}

/** 누르고 있는 Enter가 옮겨 간 자리(입력칸 · 아이콘)에 다시 들어가지 않게, 뗄 때까지 되풀이된 것을 버린다. */
export function dropHeldKey() {
  const drop = (e: KeyboardEvent) => { if (e.repeat) { e.preventDefault(); e.stopPropagation(); } };
  addEventListener("keydown", drop, true);
  addEventListener("keyup", () => removeEventListener("keydown", drop, true), { once: true, capture: true });
}
