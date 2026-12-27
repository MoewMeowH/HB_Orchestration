import { keyText, pressed } from "../shared/shortcuts";

/** 바꾸는 칸에서 누른 키: 저장할 조합이거나, 쓸 수 없는 까닭이거나, 아직 다 누르지 않음(null). */
export type Picked = { keys: string } | { why: string } | null;

const usable = /^(Key[A-Z]|Digit\d|Numpad(\d|Add|Subtract|Multiply|Divide|Decimal)|F([1-9]|1[0-2])|Space|Minus|Equal|Bracket(Left|Right)|Backslash|Semicolon|Quote|Backquote|Comma|Period|Slash)$/;
const functionKey = /^F\d+$/;
const editing = /^Ctrl\+(Key[ACVXYZ]|Shift\+Key[VZ])$/;
const windowsFirst = /^Alt\+(Shift\+)?(Space|Numpad\d|F4)$/;
const browserFirst = /^Ctrl\+(Shift\+)?(Key[NTW]|F4)$/; // 브라우저가 화면에 주지 않는다 (Chrome 실측). 데스크톱 앱에서는 오지만 설정은 모든 창에 하나다

export function pick(e: KeyboardEvent): Picked {
  if (e.isComposing) return null; // 조합이 끝난 뒤 같은 키가 한 번 더 온다
  if (e.metaKey) return { why: "Windows 키가 들어간 조합은 Windows가 먼저 써요." };
  if (/^(Control|Shift|Alt)(Left|Right)$/.test(e.code)) return null;
  const keys = pressed(e);
  if (/^Lang\d$|^(KanaMode|Convert|NonConvert)$/.test(e.code) || e.key === "HangulMode" || e.key === "HanjaMode") return { why: "한 · 영 키와 한자 키는 쓸 수 없어요." };
  if (!usable.test(e.code)) return { why: "이 키는 쓸 수 없어요." };
  if (windowsFirst.test(keys)) return { why: `${keyText(keys)}는 Windows가 먼저 써요.` };
  if (browserFirst.test(keys)) return { why: `${keyText(keys)}는 브라우저가 먼저 써요.` };
  if (editing.test(keys)) return { why: `${keyText(keys)}는 글을 고칠 때 쓰는 키예요.` };
  if (!e.ctrlKey && !e.altKey && !functionKey.test(e.code)) return { why: "Ctrl이나 Alt와 함께 누르세요. F1~F12는 혼자 써도 돼요." };
  return { keys };
}

const browserUses: Record<string, string> = {
  F1: "도움말", F3: "찾기", F5: "새로 고침", F6: "주소 칸으로 가기", F7: "커서로 읽기", F11: "전체 화면", F12: "개발자 도구", "Shift+F10": "오른쪽 메뉴",
  "Ctrl+KeyD": "즐겨찾기", "Ctrl+KeyF": "찾기", "Ctrl+KeyG": "다음 찾기", "Ctrl+KeyH": "방문 기록", "Ctrl+KeyJ": "내려받기", "Ctrl+KeyL": "주소 칸으로 가기", "Ctrl+KeyO": "파일 열기",
  "Ctrl+KeyP": "인쇄", "Ctrl+KeyR": "새로 고침", "Ctrl+KeyS": "저장", "Ctrl+KeyU": "소스 보기", "Ctrl+Shift+KeyI": "개발자 도구", "Ctrl+Shift+KeyJ": "개발자 도구", "Ctrl+Shift+KeyR": "새로 고침",
  "Ctrl+Equal": "크게 보기", "Ctrl+Minus": "작게 보기", "Ctrl+Digit0": "원래 크기로 보기",
};
/** 저장은 하지만 알릴 것 — 브라우저가 하던 일을 대신한다. */
export const browserUse = (keys: string) => browserUses[keys] ?? (/^Ctrl\+Digit[1-9]$/.test(keys) ? "탭 바꾸기" : undefined);

const mods = (keys: string) => keys.split("+").length - 1;
/** 전역 단축키로 쓸 수 없는 까닭 — 다른 앱에서도 그 키가 안 듣게 된다. */
export const whyNotEverywhere = (keys: string) => (/^(Shift\+)?F\d+$/.test(keys) ? "다른 앱에서도 가져가는 키라 Ctrl이나 Alt와 함께 누르세요." : undefined);
/** 저장은 하지만 알릴 것. */
export const everywhereNote = (keys: string) => (mods(keys) < 2 ? `다른 앱에서도 ${keyText(keys)}를 이 단축키가 가져가요.` : undefined);
