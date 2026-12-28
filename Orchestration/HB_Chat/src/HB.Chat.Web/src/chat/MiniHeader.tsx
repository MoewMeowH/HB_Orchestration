import { use, useEffect, useRef, useState, type KeyboardEvent } from "react";
import type { RoomRow } from "../api-types";
import { stateText, stateTone } from "../rooms/RoomList";
import { RoomsContext } from "../rooms/useRooms";
import { desktop, usePinned } from "../shared/desktop";
import { Icon } from "../shared/Icons";
import { dropHeldKey } from "../shared/shortcuts";
import { useFace, type HeaderProps } from "./Header";

const toneOf = (r: RoomRow | undefined) => (r && stateText(r) ? stateTone(r) : null);

/** 미니 창의 한 줄 머리: 표정 · 방 이름(누르면 방 바꾸기) · 다른 방 · 큰 창. */
export function MiniHeader({ room, title, chat, face, row, alert, idle, others, quick, onPick }:
  Pick<HeaderProps, "room" | "title" | "chat" | "face" | "alert" | "idle" | "others" | "quick" | "onPick"> & { row: RoomRow | undefined }) {
  const shown = useFace(chat, face);
  const pinned = usePinned();
  const tone = alert?.tone ?? toneOf(row);
  const mode = quick ? "" : pinned === null ? "자동" : pinned === room ? "고정" : "";
  return (
    <header className="hdr">
      <span className="mini-face">
        <span className="avatar face">{shown.url && <img src={shown.url} alt="" />}<span className="avatar-letter">{chat?.conductor.letter}</span></span>
        {tone && <i className={`dot ${tone}`} />}
      </span>
      <RoomPick room={room} title={title} state={[alert?.text ?? idle, mode].filter(Boolean).join(" · ")} tone={alert?.tone} pinned={pinned} onPick={onPick} />
      {others && <button type="button" className="wait-badge other" title={others.title} onClick={others.onOpen}>다른 방 {others.count}</button>}
      {quick && <button type="button" className="btn mini-keep" title="방 목록에 보이는 방으로 만들기" aria-label="방으로 만들기" onClick={quick.keep}><Icon name="plus" /><span>방으로 만들기</span></button>}
      {quick && <button type="button" className="btn" title="이 빠른 질문 지우기" aria-label="지우기" onClick={quick.remove}><Icon name="trash" /></button>}
      {desktop
        ? <button type="button" className="mini-open" title="큰 창에서 열기" aria-label="큰 창에서 열기" onClick={desktop.openMain}><Icon name="external" /></button>
        : <a className="mini-open" title="큰 화면으로 열기" aria-label="큰 화면으로 열기" href={`/Room/${encodeURIComponent(room)}`}><Icon name="external" /></a>}
    </header>
  );
}

/** 방 이름을 누르면 펴지는 방 목록. 데스크톱에서는 고른 방에 고정하고, 브라우저에서는 옮기기만 한다. */
function RoomPick({ room, title, state, tone, pinned, onPick }: { room: string; title: string; state: string; tone?: string; pinned: string | null | undefined; onPick: (id: string) => void }) {
  const rooms = use(RoomsContext);
  const [order, setOrder] = useState<string[] | null>(null); // 연 때의 차례 — 보는 사이 방이 위로 올라와 다른 방을 누르지 않게. null이면 닫힘
  const open = order !== null;
  const waiting = !rooms; // 목록이 오기 전에 폈으면 온 뒤에 초점을 주고 그때 차례를 붙잡는다
  if (order?.length === 0 && rooms?.length) setOrder(rooms.map((r) => r.id));
  const box = useRef<HTMLDivElement>(null);
  const list = useRef<HTMLDivElement>(null);
  const button = useRef<HTMLButtonElement>(null);
  const close = () => setOrder(null);
  useEffect(() => {
    if (open) (list.current?.querySelector<HTMLElement>("[aria-checked=true]") ?? list.current?.querySelector<HTMLElement>("button"))?.focus();
  }, [open, waiting]);
  useEffect(() => {
    if (!open) return;
    const out = (e: PointerEvent) => { if (!box.current?.contains(e.target as Node)) close(); };
    const away = () => { // 위젯 틀을 누르거나 창을 떠남 — 틀 안의 누름은 여기로 오지 않는다
      if (list.current?.contains(document.activeElement)) button.current?.focus();
      close();
    };
    document.addEventListener("pointerdown", out);
    addEventListener("blur", away);
    return () => { document.removeEventListener("pointerdown", out); removeEventListener("blur", away); };
  }, [open]);

  const choose = (id: string | null) => {
    close();
    desktop?.pin(id);
    if (id === null || id === room) { button.current?.focus(); return; }
    onPick(id);
    requestAnimationFrame(() => document.querySelector<HTMLElement>("#text")?.focus()); // 고른 줄은 앞 화면과 함께 사라진다
  };
  const onKeys = (e: KeyboardEvent) => {
    if (e.key === "Enter") dropHeldKey(); // 누르고 있으면 펴진 줄이나 옮겨 간 입력칸에 다시 들어간다
    if (!open) return;
    if (e.key === "Escape") {
      e.stopPropagation();
      close();
      button.current?.focus();
      return;
    }
    const items = [...list.current!.querySelectorAll<HTMLElement>("button")];
    const at = items.indexOf(document.activeElement as HTMLElement);
    const to = { ArrowDown: (at + 1) % items.length, ArrowUp: at > 0 ? at - 1 : items.length - 1, Home: 0, End: items.length - 1 }[e.key];
    if (to === undefined) return;
    e.preventDefault();
    items[to]?.focus();
  };
  const listed = order && rooms && [...order.flatMap((id) => rooms.find((r) => r.id === id) ?? []), ...rooms.filter((r) => !order.includes(r.id))];
  const item = (key: string | null, checked: boolean) => ({ type: "button" as const, role: "menuitemradio", tabIndex: -1, "aria-checked": checked, onClick: () => choose(key) });
  return (
    <div className="mini-pick" ref={box} onKeyDown={onKeys} onBlur={(e) => { if (e.relatedTarget && !box.current?.contains(e.relatedTarget)) close(); }}>
      <div className="mini-room">
        <h1><button ref={button} type="button" title={`${title}\n누르면 방 바꾸기`} aria-haspopup="menu" aria-expanded={open} onClick={() => setOrder(open ? null : (rooms ?? []).map((r) => r.id))}>
          <span className="hdr-title">{title}</span><Icon name="chevronDown" size={12} />
        </button></h1>
        <span className={`hdr-sub ${tone ?? ""}`} role="status">{state}</span>
      </div>
      {open && (
        <div className="mini-rooms" role="menu" aria-label="방 바꾸기" ref={list}>
          {desktop && <button {...item(null, pinned === null)}><Icon name="bolt" /><span className="cut">자동 (기다리는 방 → 최근 방)</span>{pinned === null && <span className="push muted">켜짐</span>}</button>}
          {listed?.map((r) => (
            <button key={r.id} {...item(r.id, desktop ? pinned === r.id : r.id === room)} className={r.id === room ? "on" : undefined} aria-current={r.id === room || undefined} data-room={r.id} title={r.title}>
              <span className="av">{r.faceUrl ? <img src={r.faceUrl} alt="" /> : [...r.title][0]}{toneOf(r) && <i className={`dot ${toneOf(r)}`} />}</span>
              <span className="cut">{r.title}</span>
              {toneOf(r) && <span className={`push r-state ${toneOf(r)}`}>{stateText(r)}</span>}
              {pinned === r.id && <span className={toneOf(r) ? "mini-pin" : "mini-pin push"}><Icon name="pin" size={13} /></span>}
            </button>
          ))}
          {!listed && <p className="muted" role="status">방 목록을 받는 중…</p>}
        </div>
      )}
    </div>
  );
}
