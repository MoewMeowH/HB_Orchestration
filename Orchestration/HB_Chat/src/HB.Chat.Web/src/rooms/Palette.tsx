import { useEffect, useRef, useState, type KeyboardEvent, type RefObject } from "react";
import { createPortal } from "react-dom";
import type { RoomRow } from "../api-types";
import { listTime } from "../shared/format";
import { Icon, type IconName } from "../shared/Icons";
import { mini } from "../shared/nav";
import { shortcuts } from "../shared/shortcuts";

/** 명령 창에서 고를 수 있는 일 하나. */
export interface Command { id: string; name: string; icon: IconName; keys?: string; run: () => void }

interface Row { key: string; name: string; icon?: IconName; note?: string; keys?: string; run: () => void }
interface PaletteProps {
  box: RefObject<HTMLDialogElement | null>; rooms: RoomRow[] | null; current: string | null; commands: Command[];
  onRoom: (id: string) => void; onCommand: (id: string) => void; onSearch: (text: string) => void; onClosed: () => void;
}

const Recent = 8; // 빈칸일 때 보이는 방 수

/** 이름 앞이 맞는 것, 가운데가 맞는 것 차례 (같으면 받은 차례대로). */
function matches<T>(list: T[], name: (t: T) => string, text: string) {
  const at = (t: T) => name(t).toLowerCase().indexOf(text);
  return [...list.filter((t) => at(t) === 0), ...list.filter((t) => at(t) > 0)];
}

/** 누르고 있는 Enter가 옮겨 간 자리(입력칸 · 아이콘)에 다시 들어가지 않게, 뗄 때까지 되풀이된 것을 버린다. */
function dropHeldKey() {
  const drop = (e: globalThis.KeyboardEvent) => { if (e.repeat) { e.preventDefault(); e.stopPropagation(); } };
  addEventListener("keydown", drop, true);
  addEventListener("keyup", () => removeEventListener("keydown", drop, true), { once: true, capture: true });
}

/** 방 · 명령을 쳐서 바로 가는 창. 미니 창에서는 방만 — 다른 화면으로 가면 미니 모양이 풀린다. */
export function Palette(p: PaletteProps) {
  const { box } = p;
  const [query, setQuery] = useState("");
  const [picked, setPicked] = useState<string | null>(null); // 화살표로 고른 줄. 없으면 첫 줄
  const [rooms, setRooms] = useState(p.rooms); // 연 때의 차례 — 보는 사이 방이 위로 올라와 Enter가 다른 방으로 가지 않게
  if (!rooms && p.rooms) setRooms(p.rooms);
  const list = useRef<HTMLDivElement>(null);
  useEffect(() => { box.current?.showModal(); }, [box]);

  const text = query.trim().toLowerCase();
  const done = (run: () => void) => () => { box.current?.close(); run(); }; // 먼저 닫는다 — 초점이 있던 자리로 돌아온 뒤에 옮긴다
  const found = text ? matches(rooms ?? [], (r) => r.title, text) : (rooms ?? []).filter((r) => r.id !== p.current).slice(0, Recent);
  const groups: { name: string; rows: Row[] }[] = [
    { name: text ? "방" : "최근 방", rows: found.map((r) => ({ key: r.id, name: r.title, note: `${r.workspace} · ${listTime(r.lastAt)}`, run: done(() => p.onRoom(r.id)) })) },
    { name: "명령", rows: matches(p.commands, (c) => c.name, text).map((c) => ({ key: c.id, name: c.name, icon: c.icon, keys: c.keys, run: done(() => p.onCommand(c.id)) })) },
    { name: "대화", rows: text && !mini ? [{ key: "search", name: `대화 내용에서 '${query.trim()}' 찾기`, note: "방 목록의 검색으로", run: done(() => p.onSearch(query.trim())) }] : [] },
  ];
  const rows = groups.flatMap((g) => g.rows);
  const at = Math.max(0, rows.findIndex((r) => r.key === picked));
  const id = (key: string) => `palette-${key}`;
  useEffect(() => { list.current?.querySelector("[aria-selected=true]")?.scrollIntoView({ block: "nearest" }); }, [at, text]);

  const onKeys = (e: KeyboardEvent) => {
    if (e.nativeEvent.isComposing) return; // 한글 조합을 끝내는 Enter · 화살표
    const to = { ArrowDown: at + 1, ArrowUp: at - 1 }[e.key];
    if (to !== undefined) {
      e.preventDefault();
      setPicked(rows.at(to % rows.length)?.key ?? null);
    } else if (e.key === "Enter") {
      e.preventDefault();
      dropHeldKey();
      rows[at]?.run();
    }
  };
  return createPortal(
    <dialog ref={box} className="palette" aria-label={shortcuts.palette.name} onClose={p.onClosed} onPointerDown={(e) => { if (e.target === e.currentTarget) box.current?.close(); }}>
      <input className="palette-text" type="text" role="combobox" aria-expanded aria-autocomplete="list" aria-controls="palette-list" aria-activedescendant={rows[at] && id(rows[at].key)} aria-label={shortcuts.palette.name}
        placeholder={mini ? "방 이름" : "방 이름이나 명령"} maxLength={100} value={query} onChange={(e) => { setQuery(e.target.value); setPicked(null); }} onKeyDown={onKeys} />
      <div className="palette-list" id="palette-list" role="listbox" aria-label="찾은 것" ref={list}>
        {groups.map((g) => g.rows.length > 0 && (
          <div key={g.name} role="group" aria-label={g.name}>
            <div className="palette-head" aria-hidden="true">{g.name}</div>
            {g.rows.map((r) => (
              <div key={r.key} id={id(r.key)} className="palette-row" role="option" aria-selected={r === rows[at]} data-key={r.key} onClick={r.run}>
                {r.icon && <Icon name={r.icon} />}<span className="cut">{r.name}</span>
                {r.note && <span className="push muted">{r.note}</span>}{r.keys && <kbd className="push">{r.keys}</kbd>}
              </div>
            ))}
          </div>
        ))}
        {rows.length === 0 && <p className="muted" role="status">{rooms || !mini ? "맞는 것이 없어요." : "방 목록을 받는 중…"}</p>}
      </div>
    </dialog>,
    document.body,
  );
}
