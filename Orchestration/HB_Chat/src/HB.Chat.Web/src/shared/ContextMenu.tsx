import { createContext, useCallback, useLayoutEffect, useMemo, useRef, useState, type KeyboardEvent, type MouseEvent, type ReactNode } from "react";
import { dropHeldKey } from "./shortcuts";

/** 누를 것 하나, 또는 가름선. */
type MenuItem = { name: string; run: () => void } | "-";
/** 조건에 맞지 않아 빠지는 자리(false 등)를 섞어 적는다. */
export type MenuItems = (MenuItem | false | null | undefined)[];

interface Menus {
  /** 우클릭한 자리에 메뉴를 연다. 브라우저 메뉴를 써야 하는 때(Shift · 손가락 · 글 쓰는 칸 · 항목 없음)는 그대로 둔다. */
  open: (e: MouseEvent, items: MenuItems) => void;
  /** 이 PC에 Windows 터미널 · Rider가 있는가. */
  terminal: boolean; rider: boolean;
}
export const MenuContext = createContext<Menus>({ open: () => {}, terminal: false, rider: false });

interface Opened { id: number; x: number; y: number; items: MenuItem[]; byKey: boolean }

const Edge = 4; // 화면 끝과의 사이

/** 빠진 자리를 걷고, 앞뒤에 오거나 겹친 가름선을 뺀다. */
function tidy(items: MenuItems): MenuItem[] {
  const left = items.filter((i): i is MenuItem => !!i);
  return left.filter((i, at) => i !== "-" || (at > 0 && left[at - 1] !== "-" && left.slice(at).some((next) => next !== "-")));
}

/** 우클릭 메뉴를 화면에 하나만 띄운다. */
export function ContextMenus({ terminal, rider, children }: { terminal: boolean; rider: boolean; children: ReactNode }) {
  const [menu, setMenu] = useState<Opened | null>(null);
  const count = useRef(0);
  const open = useCallback((e: MouseEvent, items: MenuItems) => {
    if (e.shiftKey || (e.nativeEvent as PointerEvent).pointerType === "touch" || (e.target as Element).closest("input, textarea, select")) return;
    const list = tidy(items);
    if (list.length === 0) return;
    e.preventDefault();
    setMenu({ id: ++count.current, x: e.clientX, y: e.clientY, items: list, byKey: e.button !== 2 });
  }, []);
  const value = useMemo(() => ({ open, terminal, rider }), [open, terminal, rider]);
  return (
    <MenuContext value={value}>
      {children}
      {menu && <Popup key={menu.id} menu={menu} onClosed={() => setMenu((now) => (now === menu ? null : now))} />}
    </MenuContext>
  );
}

/** 밖을 누르면 닫히는 것 · 맨 위에 뜨는 것 · 초점을 있던 곳으로 돌려주는 것은 브라우저의 popover가 한다. */
function Popup({ menu, onClosed }: { menu: Opened; onClosed: () => void }) {
  const box = useRef<HTMLDivElement>(null);
  useLayoutEffect(() => {
    const el = box.current!;
    el.showPopover();
    const { offsetWidth: w, offsetHeight: h } = el;
    el.style.left = `${Math.max(Edge, Math.min(menu.x, innerWidth - w - Edge))}px`;
    el.style.top = `${menu.y + h + Edge <= innerHeight ? menu.y : Math.max(Edge, menu.y - h)}px`; // 아래가 모자라면 위로
    (menu.byKey ? el.querySelector("button")! : el).focus({ preventScroll: true });
    // 스크롤 알림(scroll)은 흐르는 답이 저절로 내려갈 때도 온다 — 사람이 굴릴 때만 닫는다
    const close = () => el.hidePopover();
    const onWheel = (e: WheelEvent) => { if (!(e.target instanceof Node && el.contains(e.target) && el.scrollHeight > el.clientHeight)) close(); }; // 창보다 긴 메뉴는 안에서 굴려 본다
    addEventListener("wheel", onWheel, { passive: true });
    addEventListener("resize", close);
    addEventListener("blur", close);
    return () => {
      removeEventListener("wheel", onWheel);
      removeEventListener("resize", close);
      removeEventListener("blur", close);
    };
  }, [menu]);
  const onKeyDown = (e: KeyboardEvent) => {
    e.stopPropagation(); // Esc가 곁칸까지 닫거나 단축키가 뒤 화면에 듣지 않게
    if (e.key === "Tab") { e.preventDefault(); box.current!.hidePopover(); return; }
    if (e.key === "Enter") { dropHeldKey(); return; }
    const buttons = [...box.current!.querySelectorAll("button")];
    const at = buttons.indexOf(document.activeElement as HTMLButtonElement);
    const to = { ArrowDown: at + 1, ArrowUp: at < 0 ? -1 : at - 1, Home: 0, End: -1 }[e.key];
    if (to === undefined) return;
    e.preventDefault();
    buttons.at(to % buttons.length)!.focus();
  };
  return (
    <div ref={box} popover="auto" role="menu" tabIndex={-1} className="menu-items ctx-menu" onKeyDown={onKeyDown} onContextMenu={(e) => e.preventDefault()}
      onToggle={(e) => { if (e.newState === "closed") onClosed(); }}>
      {menu.items.map((i, at) => (i === "-" ? <hr key={at} /> : <button key={at} type="button" role="menuitem" tabIndex={-1} onClick={() => { box.current!.hidePopover(); i.run(); }}>{i.name}</button>))}
    </div>
  );
}
