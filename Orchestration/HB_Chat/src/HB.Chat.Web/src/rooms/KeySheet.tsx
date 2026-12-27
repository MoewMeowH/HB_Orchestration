import { useEffect, type RefObject } from "react";
import { createPortal } from "react-dom";
import { Icon } from "../shared/Icons";
import { mini, phone } from "../shared/nav";
import { fixedKeys, heldHotkey, hotkeyIds, hotkeyOf, hotkeys, keyText, shortcutIds, shortcuts, useKeys, useSavedShortcuts } from "../shared/shortcuts";

/** 지금 듣는 단축키를 한눈에. 미니 창에는 방 목록 · 설정이 없으니 그 줄과 단추를, 좁은 창에서는 듣지 않는 방 목록 줄을, 폰에서는 막힌 설정으로 가는 단추를 뺀다. */
export function KeySheet({ box, narrow, onSettings, onClosed }: { box: RefObject<HTMLDialogElement | null>; narrow: boolean; onSettings: () => void; onClosed: () => void }) {
  const keys = useKeys();
  const saved = useSavedShortcuts();
  useEffect(() => { box.current?.showModal(); }, [box]);
  const row = (name: string, now: string[], none = "꺼짐") => (
    <li key={name}><span className="grow">{name}</span>{now.length ? now.map((k) => <kbd key={k}>{k}</kbd>) : <span className="muted">{none}</span>}</li>
  );
  const heard = (combo: string) => (combo ? [keyText(combo)] : []);
  return createPortal(
    <dialog ref={box} className="picker key-sheet" aria-label={shortcuts.overview.name} onClose={onClosed} onPointerDown={(e) => { if (e.target === e.currentTarget) box.current?.close(); }}>
      <div className="picker-top">
        <h2>단축키</h2>
        <button type="button" className="btn push" title="닫기 (Esc)" aria-label="닫기" onClick={() => box.current?.close()}><Icon name="x" /></button>
      </div>
      <div className="key-cols">
        <ul className="set-rows keys">{shortcutIds.filter((id) => !(mini || narrow) || id !== "rooms").map((id) => row(shortcuts[id].name, heard(keys[id])))}</ul>
        <ul className="set-rows keys">
          {hotkeyIds.map((id) => { const { held, error, off } = heldHotkey(id, saved); return row(hotkeys[id].name, heard(held), error ? "등록 못 함" : off && hotkeyOf(id, saved) ? "데스크톱 앱에서" : undefined); })}
          {fixedKeys.map((f) => row(f.name, f.keys))}
        </ul>
      </div>
      {!mini && !phone && <div><button type="button" className="btn" onClick={() => { box.current?.close(); onSettings(); }}>설정에서 바꾸기</button></div>}
    </dialog>,
    document.body,
  );
}
