import { useEffect, useEffectEvent, useRef, useState } from "react";
import { fixedKeys, keyText, shortcutIds, shortcuts, useKeys, useSavedShortcuts, type Shortcut } from "../shared/shortcuts";
import { Section, useSave, Warn } from "./parts";
import { browserUse, pick } from "./shortcutKeys";

const giveUpMs = 20_000; // 누르지 않고 두면 그만둔다

/** 단축키 보기 · 바꾸기. onSaved는 저장된 것을 다시 받는다. */
export function Shortcuts({ onSaved }: { onSaved: () => void }) {
  const keys = useKeys();
  const saved = useSavedShortcuts();
  const save = useSave(onSaved);
  const [asking, setAsking] = useState<{ id: Shortcut; why?: string } | null>(null); // 키를 받는 줄
  const [told, setTold] = useState<{ id: Shortcut; text: string } | null>(null); // 저장한 줄 아래에 남는 글
  const box = useRef<HTMLDivElement>(null);
  const user = (combo: string, but: Shortcut) => shortcutIds.find((id) => id !== but && keys[id] === combo);

  const send = (id: Shortcut, handler: string, more: Record<string, string> = {}, text?: string) => {
    setTold(null);
    void save.run(handler, { name: id, ...more }).then((ok) => { if (ok && text) setTold({ id, text }); });
  };
  const reset = (id: Shortcut) => {
    const other = user(shortcuts[id].keys, id);
    if (other) setTold({ id, text: `기본 키 ${keyText(shortcuts[id].keys)}를 '${shortcuts[other].name}'에 쓰고 있어요. 그쪽을 먼저 바꾸세요.` });
    else send(id, "ShortcutReset");
  };
  /** 바꾸는 칸을 닫고 초점을 그 줄의 바꾸기 단추로. */
  const close = (id: Shortcut) => {
    setAsking(null);
    requestAnimationFrame(() => box.current?.querySelector<HTMLElement>(`[data-shortcut=${id}] [data-change]`)?.focus());
  };
  const take = (id: Shortcut, combo: string) => {
    const other = user(combo, id);
    if (other) { setAsking({ id, why: `${keyText(combo)}는 '${shortcuts[other].name}'에 쓰고 있어요. 다른 키를 누르세요.` }); return; }
    close(id);
    if (combo === keys[id]) return;
    if (combo === shortcuts[id].keys) { send(id, "ShortcutReset"); return; }
    const use = browserUse(combo);
    send(id, "ShortcutSave", { keys: combo }, use && `브라우저의 '${use}' 대신 움직여요.`);
  };

  return (
    <div ref={box}>
      <Section title="이 앱 안에서" save={save}>
        {saved.error && <Warn>저장된 단축키를 읽지 못해 기본 키로 듣고 있어요. 고치기 전에는 바꿀 수 없어요 — {saved.error}</Warn>}
        <ul className="set-rows keys">
          {shortcutIds.map((id) => {
            const taking = asking?.id === id;
            const note = taking ? asking.why : told?.id === id ? told.text : undefined;
            return (
              <li key={id} data-shortcut={id}>
                <div className="grow">{shortcuts[id].name}{note && <p className="warn-text note" role="status">{note}</p>}</div>
                {taking
                  ? <KeyField name={shortcuts[id].name} onKeys={(combo) => take(id, combo)} onWhy={(why) => setAsking({ id, why })} onStop={() => close(id)} onLeave={() => setAsking(null)} />
                  : <div className="key-set">
                    {keys[id] ? <kbd>{keyText(keys[id])}</kbd> : <span className="muted">꺼짐</span>}
                    <button type="button" className="btn" data-change aria-label={`${shortcuts[id].name} 바꾸기`} onClick={() => { setTold(null); setAsking({ id }); }}>바꾸기</button>
                    <button type="button" className="btn" aria-label={`${shortcuts[id].name} 기본값으로`} onClick={() => reset(id)}>기본값</button>
                    <button type="button" className="btn" aria-label={`${shortcuts[id].name} 끄기`} onClick={() => send(id, "ShortcutOff")}>끄기</button>
                  </div>}
              </li>
            );
          })}
        </ul>
      </Section>
      <Section title="바꿀 수 없는 키">
        <ul className="set-rows keys">
          {fixedKeys.map((f) => <li key={f.name}><span className="grow">{f.name}</span>{f.keys.map((k) => <kbd key={k}>{k}</kbd>)}<span className="muted">고정</span></li>)}
        </ul>
      </Section>
    </div>
  );
}

/** 새 키를 받는 칸. 받는 동안 누른 키는 다른 곳에 가지 않는다. Esc는 그만두기, Tab은 빠져나가기. */
function KeyField({ name, onKeys, onWhy, onStop, onLeave }: { name: string; onKeys: (keys: string) => void; onWhy: (why: string) => void; onStop: () => void; onLeave: () => void }) {
  const field = useRef<HTMLButtonElement>(null);
  const onKey = useEffectEvent((e: KeyboardEvent) => {
    if (e.key === "Tab" && !e.ctrlKey && !e.altKey) return; // 초점이 나가며 닫힌다
    e.preventDefault();
    e.stopPropagation();
    if (e.repeat) return;
    if (e.key === "Escape") { onStop(); return; }
    const got = pick(e);
    if (got) if ("keys" in got) onKeys(got.keys); else onWhy(got.why);
  });
  const stop = useEffectEvent(onStop);
  useEffect(() => {
    field.current?.focus();
    const key = (e: KeyboardEvent) => onKey(e);
    addEventListener("keydown", key, true); // 다른 단축키보다 먼저
    const timer = setTimeout(() => stop(), giveUpMs);
    return () => { removeEventListener("keydown", key, true); clearTimeout(timer); };
  }, []);
  return <button type="button" ref={field} className="key-field" aria-label={`${name} — 새 키를 누르세요. Esc로 그만두기`} onBlur={onLeave} onClick={onStop}>새 키를 누르세요… (Esc 그만두기)</button>;
}
