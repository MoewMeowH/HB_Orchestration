import { useCallback, useEffect, useEffectEvent, useMemo, useRef, useState, type ReactNode } from "react";
import type { HomeJson, ShortcutsJson } from "./api-types";
import { RoomView } from "./chat/RoomView";
import { NewRoom, StoreNotice } from "./home/NewRoom";
import { Schedules } from "./home/Schedules";
import { AllTodos } from "./home/Todos";
import { Trash } from "./home/Trash";
import { Records, type RecordsPlace } from "./records/Records";
import { Palette, type Command } from "./rooms/Palette";
import { KeySheet } from "./rooms/KeySheet";
import { pinRoom } from "./rooms/actions";
import { RoomList } from "./rooms/RoomList";
import { RoomsContext, useRooms } from "./rooms/useRooms";
import { Settings } from "./settings/Settings";
import { getJson } from "./shared/api";
import { ContextMenus } from "./shared/ContextMenu";
import { appName, mini, newRoomPage, phone, roomPage, type Go } from "./shared/nav";
import { hears, isKey, shortcuts, takeShortcuts, useKeys, type Shortcut } from "./shared/shortcuts";
import { useStoredFlag } from "./shared/stored";
import { useLive, useMedia } from "./shared/useLive";
import { useJson } from "./shared/useRoomJson";

type Place = { view: "home" | "trash" | "schedule" | "todos" | "settings"; room: null; hash: string; workspace: string | null } | { view: "records"; room: null; hash: string } & RecordsPlace | { view: "room"; room: string; hash: string };

function placeInUrl(): Place {
  const room = /^\/Room\/([^/]+)/i.exec(location.pathname)?.[1];
  const { hash } = location;
  if (room) return { view: "room", room, hash };
  const [, page, id] = /^\/(Runs|Verdicts|Sessions)(?:\/([^/]+))?\/?$/i.exec(location.pathname) ?? [];
  if (page) return { view: "records", room: null, hash, tab: page.toLowerCase() as RecordsPlace["tab"], id: id ?? null, query: location.search };
  const query = new URLSearchParams(location.search);
  const asks = (name: string) => ["1", "true"].includes(query.get(name) ?? "");
  return { view: /^\/Settings\/?$/i.test(location.pathname) ? "settings" : asks("trash") ? "trash" : asks("schedule") ? "schedule" : asks("todos") ? "todos" : "home", room: null, hash, workspace: query.get("workspace") };
}

/** 테마와 바꾼 단축키. load는 바로, soon은 방 신호처럼 몰려 오는 때에 0.3초에 한 번만 다시 읽는다. */
function useAppearance() {
  const timer = useRef<ReturnType<typeof setTimeout> | null>(null);
  const seq = useRef(0);
  const shown = useRef(0); // 지금 보이는 답이 몇 번째 요청의 것인가 — 늦게 온 옛 답이 덮지 않게
  const load = useCallback(() => {
    const mine = ++seq.current;
    getJson<{ theme: string; shortcuts?: ShortcutsJson }>("/api/appearance").then((a) => { if (mine > shown.current) { shown.current = mine; document.documentElement.dataset.theme = a.theme; takeShortcuts(a.shortcuts); } }, () => { /* 기본 어두운 색 그대로 */ });
  }, []);
  const soon = useCallback(() => { timer.current ??= setTimeout(() => { timer.current = null; load(); }, 300); }, [load]);
  useEffect(() => {
    load();
    return () => { if (timer.current) clearTimeout(timer.current); timer.current = null; };
  }, [load]);
  return { load, soon };
}

export function App() {
  const [place, setPlace] = useState(placeInUrl);
  const { room } = place;
  const { rooms: all, error, side, limits, load } = useRooms();
  const rooms = useMemo(() => all && all.filter((r) => !r.quick && !r.offList), [all]); // 목록에 없는 방: 빠른 질문은 연 화면과 검색에서, 조용한 예약 방은 예약 화면에서 본다
  const { load: loadTheme, soon: themeSoon } = useAppearance();
  const keys = useKeys();
  const [company, setCompany] = useStoredFlag("hbchat.company", false); // 표정 · 스티커 · 프로필 그림 숨김
  useEffect(() => { document.documentElement.classList.toggle("company", company); }, [company]);

  const narrow = useMedia("(max-width: 760px)");
  const [listOpen, setListOpen] = useState(false); // 좁은 창: 목록이 겹쳐 열린다
  const [listShown, setListShown] = useStoredFlag("hbchat.rooms", true); // 넓은 창: 접을 수 있다 (Ctrl+B)
  const listFirst = phone && narrow && place.view === "home" && place.hash !== "#new" && !place.workspace; // 폰의 첫 화면은 방 목록
  const search = useRef<HTMLInputElement>(null);
  const [query, setQuery] = useState(""); // 방 · 대화 검색 칸의 글
  const showList = (show: boolean) => {
    const at = document.activeElement;
    if (narrow) setListOpen(show); else setListShown(show);
    if (phone && narrow && show) return; // 검색칸에 초점을 주면 화면 키보드가 목록을 가린다
    // 사라진 단추에 초점이 남지 않게만 옮긴다 — 입력칸에서 Ctrl+B를 누른 경우는 그대로
    if (at?.closest(".sidebar, .list-btn")) requestAnimationFrame(() => (show ? search.current : document.querySelector<HTMLElement>(".list-btn"))?.focus());
  };
  const palette = useRef<HTMLDialogElement>(null);
  const [asking, setAsking] = useState<Command[] | null>(null); // 명령 창이 열려 있으면 그때 고를 수 있던 명령들
  const sheet = useRef<HTMLDialogElement>(null);
  const [showing, setShowing] = useState(false); // 단축키 한눈에 보기
  const [hint, setHint] = useState<{ text: string } | null>(null); // 잠깐 보이는 글
  useEffect(() => {
    if (!hint) return;
    const timer = setTimeout(() => setHint(null), 2500);
    return () => clearTimeout(timer);
  }, [hint]);
  const roomCommands = useRef<() => Command[]>(null); // 열린 방의 명령 (찾기 · 곁칸)
  const onKey = useEffectEvent((e: KeyboardEvent) => {
    if (palette.current ? isKey("palette", e) : hears("palette", e)) {
      e.preventDefault();
      if (e.repeat) return;
      if (palette.current) palette.current.close(); else run("palette");
      return;
    }
    if (sheet.current ? isKey("overview", e) : hears("overview", e)) {
      e.preventDefault();
      if (e.repeat) return;
      if (sheet.current) sheet.current.close(); else run("overview");
      return;
    }
    if (hears("waiting", e)) {
      e.preventDefault();
      if (!e.repeat) run("waiting");
      return;
    }
    if (mini || narrow || !hears("rooms", e)) return;
    e.preventDefault();
    if (!e.repeat) showList(!listShown);
  });
  useEffect(() => {
    const key = (e: KeyboardEvent) => onKey(e);
    addEventListener("keydown", key);
    return () => removeEventListener("keydown", key);
  }, []);

  const [reveal, setReveal] = useState<{ line: number } | null>(null); // 검색에서 고른 말
  useEffect(() => {
    const back = () => { setPlace(placeInUrl()); setReveal(null); setListOpen(false); };
    addEventListener("popstate", back); // 주소의 #만 바뀌어도 온다
    return () => removeEventListener("popstate", back);
  }, []);
  const go: Go = (url) => {
    if (url !== location.pathname + location.search + location.hash) history.pushState(null, "", url);
    setPlace(placeInUrl());
    setReveal(null);
    setListOpen(false);
  };
  const pick = (id: string | null, line?: number) => {
    go(id ? roomPage(id) : "/");
    if (line !== undefined) setReveal({ line });
  };
  const row = all?.find((r) => r.id === room);
  const canPin = row && !row.quick && (row.pinned || !rooms?.some((r) => r.id === row.lead)); // 하위 방은 총괄 방을 따라간다. 고정한 뒤 하위 방이 된 것은 풀 수만 있다
  const hiding = narrow ? listOpen : listShown;
  // 하는 일이 다르면 id도 다르게 — 창을 연 사이 상태가 바뀌어도 글과 반대로 뒤집지 않는다
  const commands = (): Command[] => mini ? [] : [
    { id: "new", name: "새 방", icon: "plus", run: () => leave(newRoomPage) },
    ...(listFirst ? [] : [{ id: hiding ? "list-hide" : "list-show", name: hiding ? "방 목록 접기" : "방 목록 펴기", icon: "sidebar" as const, keys: narrow ? undefined : keys.rooms, run: () => showList(!hiding) }]),
    ...(canPin ? [{ id: row.pinned ? "unpin" : "pin", name: row.pinned ? "이 방 고정 해제" : "이 방 고정", icon: "pin" as const, run: () => void pinRoom(row, !row.pinned, load) }] : []),
    { id: "waiting", name: shortcuts.waiting.name, icon: "alert", keys: keys.waiting, run: () => run("waiting") },
    ...(roomCommands.current?.() ?? []),
    { id: "schedule", name: "예약 작업", icon: "clock", run: () => leave("/?schedule=1") },
    { id: "todos", name: "부탁한 일 모두 보기", icon: "todos", run: () => leave("/?todos=1") },
    { id: "records", name: "외부 실행 · 판정 기록", icon: "runs", run: () => leave("/Runs") },
    { id: "sessions", name: "Claude 세션 기록", icon: "runs", run: () => leave("/Sessions") },
    ...(phone ? [] : [
      { id: "settings", name: "설정", icon: "settings" as const, run: () => leave("/Settings") },
      { id: "trash", name: "휴지통", icon: "trash" as const, run: () => leave("/?trash=1") },
      { id: "overview", name: shortcuts.overview.name, icon: "info" as const, keys: keys.overview, run: () => run("overview") },
    ]),
  ];
  /** 앱 전체 단축키의 일 (방 목록 · 방 안 찾기는 그 자리에서 한다). */
  const run = (id: Shortcut) => {
    if (id === "palette") setAsking(commands());
    if (id === "overview") { loadTheme(); setShowing(true); } // 전역 단축키를 지금 듣는지 다시 받는다
    if (id === "waiting") goWaiting();
  };
  /** 나를 기다리는 방을 오래 기다린 것부터, 지금 방 다음으로 돈다. */
  const goWaiting = () => {
    const waiting = (rooms ?? []).filter((r) => r.activity === "Approval").sort((a, b) => Date.parse(a.waitUntil ?? a.lastAt) - Date.parse(b.waitUntil ?? b.lastAt));
    const next = waiting[(waiting.findIndex((r) => r.id === room) + 1) % waiting.length];
    if (!next) setHint({ text: rooms ? "기다리는 방이 없어요" : error ? "방 목록을 받지 못했어요" : "방 목록을 받는 중이에요" });
    else if (next.id === room) setHint({ text: "이 방만 기다리고 있어요" });
    else { setHint(null); leave(roomPage(next.id)); }
  };
  /** 명령 창에서 화면을 옮긴다. 초점이 있던 칸은 앞 화면과 함께 사라지니 새 화면으로 보낸다. */
  const leave = (url: string) => {
    go(url);
    requestAnimationFrame(() => {
      const text = document.querySelector<HTMLTextAreaElement>("#text");
      (text ?? document.querySelector<HTMLElement>(".page"))?.focus();
      text?.setSelectionRange(text.value.length, text.value.length);
    });
  };
  const searchFor = (text: string) => {
    setQuery(text);
    if (narrow) setListOpen(true); else setListShown(true);
    requestAnimationFrame(() => search.current?.focus());
  };
  const onList = () => showList(narrow ? !listOpen : true);
  const page = { onList, onRooms: load, onTheme: themeSoon };
  return (
    <ContextMenus terminal={!!side?.terminal} rider={!!side?.rider}><div className={`app${mini ? " mini" : ""}${listOpen ? " list-open" : ""}${listShown ? "" : " rooms-hidden"}${listFirst ? " phone-home" : ""}`}>
      {!mini && <RoomList rooms={rooms} error={error} side={side} limits={limits} current={room}
        company={company} onCompany={setCompany} search={search} query={query} onQuery={setQuery} onPick={pick} onHide={() => showList(false)} onReload={load} go={go} />}
      {listOpen && !listFirst && <button type="button" className="shade list" aria-label="방 목록 닫기" onClick={() => setListOpen(false)} />}
      <RoomsContext value={rooms}>{place.view === "room"
        ? <RoomView key={place.room} room={place.room} row={row} canPin={!!canPin} commands={roomCommands} reveal={reveal} missing={!!all && !row}
            others={rooms?.filter((r) => r.activity === "Approval" && r.id !== room) ?? []} subs={rooms?.filter((r) => r.lead === room) ?? []} onPick={pick} onList={onList} onRooms={load} onTheme={loadTheme} />
        : place.view === "trash" ? <Page title="휴지통" {...page}><Trash count={side?.trash} onPick={pick} onRooms={load} go={go} /></Page>
        : place.view === "schedule" ? <Page title="예약 작업" {...page}><Schedules rooms={all} onRooms={load} go={go} /></Page>
        : place.view === "todos" ? <Page title="부탁한 일" {...page}><AllTodos rooms={all} go={go} /></Page>
        : place.view === "records" ? <Page title="기록" {...page}><Records place={place} rooms={all} go={go} /></Page>
        : place.view === "settings" ? <Page title="설정" {...page}><Settings place={place} warn={!!side?.cliBanner} onTheme={loadTheme} onRun={run} go={go} /></Page>
        : listFirst ? <ListHome {...page} />
        : <Page title="새 방" {...page}><NewRoom place={place} onPick={pick} go={go} /></Page>}</RoomsContext>
      {asking && <Palette box={palette} rooms={rooms} current={room} commands={asking} onRoom={(id) => { if (id !== room) leave(roomPage(id)); }}
        onCommand={(id) => commands().find((c) => c.id === id)?.run()} onSearch={searchFor} onClosed={() => setAsking(null)} />}
      {showing && <KeySheet box={sheet} narrow={narrow} onSettings={() => leave("/Settings#tab-keys")} onClosed={() => setShowing(false)} />}
      <div className="flash" role="status">{hint?.text}</div>
    </div></ContextMenus>
  );
}

interface PageProps { onList: () => void; onRooms: () => void; onTheme: () => void }

/** 방 SSE가 없는 화면은 앱 전체 알림에 붙는다. */
function usePage(title: string, { onRooms, onTheme }: PageProps) {
  useLive("/events", () => { onRooms(); onTheme(); }); // 테마가 바뀐 것도 방 신호로 온다
  useEffect(() => { document.title = `${title} · ${appName}`; }, [title]);
}

/** 폰의 첫 화면: 방 목록이 창을 채우고, 본문은 방 색인이 깨졌다는 알림뿐이다. */
function ListHome(p: PageProps) {
  usePage("방 목록", p);
  const { data } = useJson<HomeJson>("/?handler=HomeJson", true, 0);
  return data && <StoreNotice data={data} />;
}

/** 방이 아닌 화면의 틀. */
function Page({ title, children, ...p }: { title: string; children: ReactNode } & PageProps) {
  usePage(title, p);
  return (
    <main className="main">
      <header className="hdr"><button type="button" className="btn list-btn" onClick={p.onList}>방 목록</button><h1 className="hdr-title">{title}</h1></header>
      <div className="page" tabIndex={-1}><div className="page-in">{children}</div></div>
    </main>
  );
}
