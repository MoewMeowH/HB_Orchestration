import { Fragment, useEffect, useEffectEvent, useRef, useState } from "react";
import { postPage } from "../shared/api";
import { dropHeldKey, fixedKeys, heldHotkey, hotkeyBase, hotkeyIds, hotkeyOf, hotkeys, keyText, shortcutIds, shortcuts, useKeys, useSavedShortcuts, type HotkeyId, type Shortcut } from "../shared/shortcuts";
import { Badge, Section, useSave, Warn } from "./parts";
import { browserUse, everywhereNote, pick, whyNotEverywhere } from "./shortcutKeys";

const giveUpMs = 20_000; // 누르지 않고 두면 그만둔다

/** 키캡 하나씩. 글로 이으면 "Ctrl+Shift+B" 그대로다. */
const Combo = ({ keys }: { keys: string }) => <span className="combo">{keys.split("+").map((k, i) => <Fragment key={k}>{i > 0 && "+"}<kbd>{keyText(k)}</kbd></Fragment>)}</span>;

/** held는 데스크톱 앱이 지금 듣는 키 — now를 등록하지 못하면 앞의 키로 듣는다. */
interface Line { id: Shortcut | HotkeyId; name: string; base: string; now: string; held?: string; note?: string }

const opens = ["palette", "waiting", "overview"] as const; // 단추가 따로 없는 것 — 키를 꺼도 여기서 연다

/** 단축키 보기 · 바꾸기. onSaved는 저장된 것을 다시 받고, onRun은 그 단축키의 일을 한다. */
export function Shortcuts({ onSaved, onRun }: { onSaved: () => void; onRun: (id: Shortcut) => void }) {
  const keys = useKeys();
  const saved = useSavedShortcuts();
  const save = useSave(onSaved);
  const saveHotkey = useSave(onSaved);
  const [asking, setAsking] = useState<{ id: Line["id"]; why?: string } | null>(null); // 키를 받는 줄
  const [told, setTold] = useState<{ id: Line["id"]; text: string } | null>(null); // 저장한 줄 아래에 남는 글
  const box = useRef<HTMLDivElement>(null);

  const screen: Line[] = shortcutIds.map((id) => ({ id, name: shortcuts[id].name, base: shortcuts[id].keys, now: keys[id] }));
  const desktop: Line[] = hotkeyIds.map((id) => {
    const now = hotkeyOf(id, saved);
    const { held, error } = heldHotkey(id, saved);
    return { id, name: hotkeys[id].name, base: hotkeyBase(id, saved), now, held, note: error ? `${error} ${held ? `지금은 앞의 키 ${keyText(held)}로 들어요.` : "지금은 듣지 않아요."}` : undefined };
  });
  const user = (combo: string, but: Line) => [...screen, ...desktop].find((l) => l.id !== but.id && (l.now === combo || l.held === combo));
  const isHotkey = (l: Line) => l.id in hotkeys;

  const send = (l: Line, handler: string, more: Record<string, string> = {}, text?: string) => {
    setTold(null);
    void (isHotkey(l) ? saveHotkey : save).run(handler, { name: l.id, ...more }).then((ok) => { if (ok && text) setTold({ id: l.id, text }); });
  };
  const reset = (l: Line) => {
    const other = user(l.base, l);
    if (other) setTold({ id: l.id, text: `기본 키 ${keyText(l.base)}를 '${other.name}'에 쓰고 있어요. 그쪽을 먼저 바꾸세요.` });
    else send(l, "ShortcutReset");
  };
  /** 바꾸는 칸을 닫고 초점을 그 줄의 바꾸기 단추로. */
  const close = (l: Line) => {
    setAsking(null);
    requestAnimationFrame(() => box.current?.querySelector<HTMLElement>(`[data-shortcut=${l.id}] [data-change]`)?.focus());
  };
  const take = (l: Line, combo: string) => {
    const other = user(combo, l);
    const why = other ? `${keyText(combo)}는 '${other.name}'에 쓰고 있어요. 다른 키를 누르세요.` : isHotkey(l) ? whyNotEverywhere(combo) : undefined;
    if (why) { setAsking({ id: l.id, why }); return; }
    dropHeldKey();
    close(l);
    if (combo === l.now) return;
    if (isHotkey(l)) { send(l, "ShortcutSave", { keys: combo }, everywhereNote(combo)); return; }
    if (combo === l.base) { send(l, "ShortcutReset"); return; }
    const use = browserUse(combo);
    send(l, "ShortcutSave", { keys: combo }, use && `브라우저의 '${use}' 대신 움직여요.`);
  };
  const row = (l: Line) => {
    const taking = asking?.id === l.id;
    const note = taking ? asking.why : (told?.id === l.id ? told.text : undefined) ?? l.note;
    return (
      <li key={l.id} data-shortcut={l.id}>
        <div className="grow">{l.name}{l.id in saved.keys && <> <Badge kind="on">바꿈</Badge></>}{isHotkey(l) && saved.hotkeys && l.now && <> {l.held === l.now ? <Badge kind="ok">듣는 중</Badge> : l.note && <Badge kind="warn">등록 못 함</Badge>}</>}{note && <p className="warn-text note" role="status">{note}</p>}</div>
        {taking
          ? <KeyField name={l.name} hotkeys={!!saved.hotkeys} onKeys={(combo) => take(l, combo)} onWhy={(why) => setAsking({ id: l.id, why })} onStop={() => close(l)} onLeave={() => setAsking(null)} />
          : <div className="key-set">
            {l.now ? <Combo keys={l.now} /> : <span className="muted">꺼짐</span>}
            <button type="button" className="btn" data-change aria-label={`${l.name} 바꾸기`} onClick={() => { setTold(null); setAsking({ id: l.id }); }}>바꾸기</button>
            <button type="button" className="btn" aria-label={`${l.name} 기본값으로`} onClick={() => reset(l)}>기본값</button>
            <button type="button" className="btn" aria-label={`${l.name} 끄기`} onClick={() => send(l, "ShortcutOff")}>끄기</button>
          </div>}
      </li>
    );
  };

  return (
    <div ref={box}>
      {saved.error && <Section title="저장된 단축키를 읽지 못했어요" warn><Warn>기본 키로 듣고 있어요. 고치기 전에는 바꿀 수 없어요 — {saved.error}</Warn></Section>}
      <Section title="이 앱 안에서" desc="바꾸기를 누르고 새 키를 누르면 바로 저장돼요." save={save} also="핫키 키보드">
        <ul className="set-rows keys">{screen.map(row)}</ul>
        <p className="keys-open"><span className="muted">바로 열기</span>{opens.map((id) => <button key={id} type="button" className="btn" data-run={id} onClick={() => onRun(id)}>{shortcuts[id].name}</button>)}</p>
      </Section>
      <Section title="다른 앱을 쓰는 중에도 (데스크톱 앱)" desc="데스크톱 앱이 켜져 있으면 어디서든 들어요." save={saveHotkey} also="전역 핫키">
        {!saved.hotkeys && <p className="muted note">데스크톱 앱에서 받은 상태가 없어요. 여기서 바꾼 키는 데스크톱 앱을 켜면 들어요.</p>}
        <ul className="set-rows keys">{desktop.map(row)}</ul>
      </Section>
      <Section title="바꿀 수 없는 키">
        <ul className="set-rows keys">
          {fixedKeys.map((f) => <li key={f.name}><span className="grow">{f.name}</span>{f.keys.map((k) => <Combo key={k} keys={k} />)}<span className="muted">고정</span></li>)}
        </ul>
      </Section>
    </div>
  );
}

let listening = Promise.resolve();
/** 새 키를 받기 시작함 · 끝남을 알린다. 부른 차례대로 — 줄을 바로 옮길 때 앞 줄의 끝이 뒤 줄의 시작을 지우지 않게. */
const listen = (on: boolean) => { listening = listening.then(() => postPage("/Settings", "ShortcutListen", { on: String(on) })).then(() => {}, () => { /* 비켜 주지 못하면 전역 단축키만 여기서 안 잡힌다 */ }); };

/** 새 키를 받는 칸. 받는 동안 누른 키는 다른 곳에 가지 않는다. Esc는 그만두기, Tab은 빠져나가기. hotkeys면 그동안 데스크톱 앱이 전역 단축키를 비켜 준다. */
function KeyField({ name, hotkeys, onKeys, onWhy, onStop, onLeave }: { name: string; hotkeys: boolean; onKeys: (keys: string) => void; onWhy: (why: string) => void; onStop: () => void; onLeave: () => void }) {
  const field = useRef<HTMLButtonElement>(null);
  const [tries, setTries] = useState(0); // 눌러 볼 때마다 기다리는 시간을 다시 센다
  const onKey = useEffectEvent((e: KeyboardEvent) => {
    if (e.key === "Tab" && !e.ctrlKey && !e.altKey) return; // 초점이 나가며 닫힌다
    e.preventDefault();
    e.stopPropagation();
    if (e.repeat) return;
    if (e.key === "Escape") { dropHeldKey(); onStop(); return; }
    const got = pick(e);
    if (!got) return;
    setTries((n) => n + 1);
    if ("keys" in got) onKeys(got.keys); else onWhy(got.why);
  });
  const stop = useEffectEvent(onStop);
  useEffect(() => {
    if (!hotkeys) return;
    listen(true);
    return () => listen(false);
  }, [hotkeys]);
  useEffect(() => {
    if (hotkeys && tries) listen(true); // 비켜 주는 시간도 늘린다
    const timer = setTimeout(() => stop(), giveUpMs);
    return () => clearTimeout(timer);
  }, [hotkeys, tries]);
  useEffect(() => {
    field.current?.focus();
    const key = (e: KeyboardEvent) => onKey(e);
    addEventListener("keydown", key, true); // 다른 단축키보다 먼저
    return () => removeEventListener("keydown", key, true);
  }, []);
  return <button type="button" ref={field} className="key-field" aria-label={`${name} — 새 키를 누르세요. Esc로 그만두기`} onBlur={onLeave} onClick={onStop}>새 키를 누르세요… (Esc 그만두기)</button>;
}
