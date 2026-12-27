import { createContext, useContext, useEffect, useId, useLayoutEffect, useRef, useState, type FormEvent, type ReactNode } from "react";
import { errorText, postPage, type Fields } from "../shared/api";

export interface TabProps {
  /** 보이는 탭인가 — 다시 보일 때마다 새로 받는다. */
  active: boolean;
}

export interface Save {
  busy: boolean;
  /** 마지막 저장이 남긴 글. */
  note: { ok: boolean; text: string } | null;
  /** 준비가 걸리는 칸(그림 줄이기)은 Promise로 — 그동안도 busy. */
  run: (handler: string, fields?: Fields | Promise<Fields>) => Promise<boolean>;
  clear: () => void;
}

/** 탭 JSON 고치기 — 늘 지금 값에서 고친다 (저장하는 동안 새로 받은 값을 덮지 않게). */
export type SetData<T> = (change: (now: T | null) => T | null) => void;

/** 저장이 끝날 때마다 부른다 — 왼쪽 분류의 요약을 다시 받는다. */
export const Saved = createContext<() => void>(() => {});

/** 섹션 하나의 저장: 보내는 동안 busy, 끝나면 한 일이나 실패한 까닭. 성공이든 실패든 끝나면 done(다시 받기). 한 번에 하나 — 도는 중에 또 부르면 듣지 않는다. */
export function useSave(done: () => void): Save {
  const [busy, setBusy] = useState(false);
  const [note, setNote] = useState<Save["note"]>(null);
  const running = useRef(false);
  const saved = useContext(Saved);
  const run: Save["run"] = async (handler, fields) => {
    if (running.current) return false;
    running.current = true;
    setBusy(true);
    setNote(null);
    try {
      const { text, failed } = await postPage("/Settings", handler, await fields);
      setNote({ ok: !failed, text: text ?? "저장했어요." });
      return !failed;
    } catch (e) {
      setNote({ ok: false, text: errorText(e) });
      return false;
    } finally {
      running.current = false;
      setBusy(false);
      done();
      saved();
    }
  };
  return { busy, note, run, clear: () => setNote(null) };
}

/**
 * 고른 값을 먼저 보이고 저장한다. 실패하면 바꾸기 전 값으로 — 서버에 닿지 못하면 다시 받기로도 돌아오지 않는다.
 * 저장하는 동안 또 고르면 듣지 않는다 (칸을 disabled로 잠그면 키보드 초점을 잃는다).
 */
export async function saveShown<T extends object>(save: Save, setData: SetData<T>, before: Partial<T>, after: Partial<T>, handler: string, fields: Fields): Promise<boolean> {
  if (save.busy) return false;
  setData((d) => d && { ...d, ...after });
  const ok = await save.run(handler, fields);
  if (!ok) setData((d) => d && { ...d, ...before });
  return ok;
}

/** 라디오로 고르기 — 저장하는 동안 또 고르면 마지막 것을 이어서 저장한다. 화살표 키는 지나는 칸마다 고르므로, 버리면 초점과 고른 것이 어긋난다. */
export function usePick(save: Save, send: (value: string) => void) {
  const [next, setNext] = useState<string | null>(null);
  useEffect(() => {
    if (next === null || save.busy) return;
    setNext(null);
    send(next);
  });
  return setNext;
}

/** 그 폴더 .mcp.json의 서버 항목(state는 서버의 McpState): 실행할 명령, 없거나 못 쓰면 새 방이 어떻게 되는지. */
export const mcpText = (state: string, command: string | null | undefined) =>
  state === "unreadable" ? ".mcp.json을 읽지 못함 (고치기 전에는 새 방의 첫 말이 막힘)"
    : state === "placeholder" ? "견본 그대로 (<publish 폴더>를 고치기 전에는 연결 안 됨)"
      : command ?? "없음 (새 방은 연결을 끈 채 시작)";

/** 주소의 #으로 가리킨 섹션 (/Settings#cli). 옮겨 올 때마다 새 객체. */
export const SectionTarget = createContext<{ hash: string }>({ hash: "" });

/** 카드 · 받기 하나가 검색에 알리는 것: 찾은 카드 · 아직 받는 중 · 받지 못함. */
export type Found = "hit" | "wait" | "fail";
/** 설정 전체 검색. words가 비면 검색하지 않는 중. */
export const Search = createContext<{ words: string[]; tell: (key: string, found: Found | null) => void }>({ words: [], tell: () => {} });

function useTell(key: string, found: Found | null) {
  const { tell } = useContext(Search);
  useEffect(() => {
    if (!found) return;
    tell(key, found);
    return () => tell(key, null);
  }, [tell, key, found]);
}

/** 카드에서 찾을 글: 보이는 글(접어 둔 설명 포함)과 칸에 든 글 · 이름표. */
const textOf = (box: HTMLElement) => [box.textContent, ...[...box.querySelectorAll<HTMLInputElement | HTMLTextAreaElement>("input.field, textarea.field")].flatMap((f) => [f.value, f.placeholder, f.ariaLabel])].join(" ").toLowerCase();

/** 이 카드가 지금 찾는 글에 맞는가. 한 번 맞은 카드는 찾는 글이 바뀔 때까지 남는다 — 검색 중에 고치거나 저장해도 하던 카드가 사라지지 않게. */
function useFound(box: { current: HTMLElement | null }, also: string) {
  const { words } = useContext(Search);
  const asked = words.join(" ");
  const [matched, setMatched] = useState("");
  // 카드 안의 값은 자식이 그린다 — 그릴 때마다 DOM의 글을 본다 (맞은 뒤에는 보지 않는다)
  useLayoutEffect(() => {
    if (matched === asked) return;
    if (!asked) { setMatched(""); return; }
    const text = `${also} ${textOf(box.current!)}`.toLowerCase();
    if (words.every((w) => text.includes(w))) setMatched(asked);
  });
  return !asked || matched === asked;
}

interface SectionProps {
  id?: string;
  title: string;
  /** 제목 옆의 지금 상태. */
  badge?: ReactNode;
  /** 제목 아래 한두 줄. */
  desc?: ReactNode;
  /** 머리 오른쪽의 단추. */
  action?: ReactNode;
  warn?: boolean;
  save?: Save;
  /** 화면에는 없지만 이 카드를 찾을 때 칠 만한 말. */
  also?: string;
  children?: ReactNode;
}

/** 설정 카드 하나. */
export function Section({ id, title, badge, desc, action, warn, save, also = "", children }: SectionProps) {
  const box = useRef<HTMLElement>(null);
  const target = useContext(SectionTarget);
  const shown = useFound(box, also);
  const searching = useContext(Search).words.length > 0;
  useTell(useId(), searching && shown ? "hit" : null);
  useEffect(() => { if (id && target.hash === `#${id}`) box.current?.scrollIntoView(); }, [target, id]);
  return (
    <section ref={box} id={id} className={warn ? "s-card warn" : "s-card"} hidden={!shown}>
      <header className="s-head">
        <div className="grow"><h3 tabIndex={-1}>{title}{badge && <> {badge}</>}</h3>{desc && <p className="muted note">{desc}</p>}</div>
        {action}
      </header>
      <div className="s-body">
        {children}
        {save?.busy ? <p className="muted note" role="status">처리하는 중…</p> : save?.note && <p className={save.note.ok ? "ok note" : "error-line"} role={save.note.ok ? "status" : "alert"}>{save.note.text}</p>}
      </div>
    </section>
  );
}

/** 상태 배지: ok 정상 · warn 봐야 함 · on 고른 것 · 없으면 그냥 정보. */
export const Badge = ({ kind, title, children }: { kind?: "ok" | "warn" | "on"; title?: string; children: ReactNode }) => <span className={kind ? `badge ${kind}` : "badge"} title={title}>{children}</span>;

interface SwitchProps { checked: boolean; disabled?: boolean; name?: string; value?: string; onChange: (on: boolean) => void }

/** 켬 · 끔이 글로도 보이는 스위치. */
export const Toggle = ({ children, onChange, ...input }: SwitchProps & { children: ReactNode }) => (
  <label className="toggle">{children}<span className="on-off" aria-hidden="true">{input.checked ? "켬" : "끔"}</span><input type="checkbox" role="switch" className="switch" {...input} onChange={(e) => onChange(e.target.checked)} /></label>
);

/** 한 줄 전체가 스위치인 설정: 왼쪽에 이름과 한 줄 설명, 오른쪽에 켬 · 끔. */
export function SwitchRow({ title, badge, sub, onChange, ...input }: SwitchProps & { title: string; badge?: ReactNode; sub: ReactNode }) {
  const id = useId();
  return (
    <label className="toggle s-row">
      <span className="grow"><b id={`${id}t`}>{title}</b>{badge && <> {badge}</>}<span id={`${id}s`} className="s-sub">{sub}</span></span>
      <span className="on-off" aria-hidden="true">{input.checked ? "켬" : "끔"}</span>
      <input type="checkbox" role="switch" className="switch" aria-labelledby={`${id}t`} aria-describedby={`${id}s`} {...input} onChange={(e) => onChange(e.target.checked)} />
    </label>
  );
}

/** 탭 맨 위의 상태 한 칸 — 누르면 그 카드로 간다. */
export interface TileProps { to: string; label: string; value: string; sub: string; kind?: "ok" | "warn" }

export const Tiles = ({ label, tiles }: { label: string; tiles: TileProps[] }) => (
  <div className="tiles" role="group" aria-label={label}>
    {tiles.map((t) => (
      <button key={t.label} type="button" className={t.kind === "warn" ? "tile warn" : "tile"} onClick={() => {
        const card = document.getElementById(t.to);
        card?.scrollIntoView();
        card?.querySelector("h3")?.focus({ preventScroll: true });
      }}>
        <span className="muted">{t.label}</span>
        <b className={t.kind === "ok" ? "ok" : t.kind === "warn" ? "warn-text" : undefined}>{t.value}</b>
        <span className="tile-sub">{t.sub}</span>
      </button>
    ))}
  </div>
);

/** 탭 하나의 받기 상태. 받은 값이 있을 때는 오류만 — 옛 값을 보고 있다는 뜻이다. */
export function Loading({ error, onRetry, has = false }: { error: string | null; onRetry: () => void; has?: boolean }) {
  useTell(useId(), has ? null : error ? "fail" : "wait");
  return error ? <p className="error-line load" role="alert">설정을 {has && "새로 "}받지 못했어요 — {error} <button type="button" className="link" onClick={onRetry}>다시</button></p> : has ? null : <p className="muted load">받는 중…</p>;
}

export const Warn = ({ children }: { children: ReactNode }) => <p className="warn-text note">{children}</p>;

/** 위험을 안다는 확인 칸이 있는 더하기 양식. 성공하면 비운다. */
export function AddForm({ save, handler, confirmText, submit = "더하기", onAdded, children }: { save: Save; handler: string; confirmText?: string; submit?: string; onAdded?: () => void; children: ReactNode }) {
  const send = async (e: FormEvent<HTMLFormElement>) => {
    e.preventDefault();
    const form = e.currentTarget;
    const read = () => Object.fromEntries(new FormData(form));
    const fields = read();
    if (!await save.run(handler, fields)) return;
    const now = read();
    if (Object.keys({ ...fields, ...now }).some((k) => fields[k] !== now[k])) return; // 그동안 다음 것을 쓰기 시작했으면 남긴다
    form.reset();
    onAdded?.();
  };
  return (
    <form className="add-form" onSubmit={(e) => void send(e)}>
      {children}
      {confirmText && <label className="check muted"><input type="checkbox" name="confirm" value="true" required /> {confirmText}</label>}
      <button type="submit" className="btn primary" disabled={save.busy}>{submit}</button>
    </form>
  );
}
