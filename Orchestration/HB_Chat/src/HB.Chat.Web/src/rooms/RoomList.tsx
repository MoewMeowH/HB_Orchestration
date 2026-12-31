import { Fragment, use, useEffect, useRef, useState, type MouseEvent, type RefObject } from "react";
import type { LimitsJson, RoomRow, SideJson } from "../api-types";
import { Rename } from "../chat/Header";
import { Notices } from "../remote/Notices";
import { Rebuild } from "../remote/Rebuild";
import { errorText, post, roomUrl } from "../shared/api";
import { MenuContext } from "../shared/ContextMenu";
import { listTime } from "../shared/format";
import { Icon } from "../shared/Icons";
import { launch } from "../shared/launch";
import { appName, inApp, newRoomPage, phone, roomPage, type Go } from "../shared/nav";
import { keyHint, useKeys } from "../shared/shortcuts";
import { useStoredSet } from "../shared/stored";
import { copyFolder, forkRoom, pinRoom, trashRoom } from "./actions";
import { LimitAlerts, Limits } from "./Limits";
import { SearchHits } from "./Search";

export const stateText = (r: RoomRow) =>
  r.activity === "Approval" ? (r.face === "Question" ? "답 기다림" : "승인 기다림")
  : r.activity === "Busy" ? `실행 중${r.steps ? ` ${r.steps}` : ""}`
  : r.background > 0 ? `백그라운드 ${r.background}` // 답은 끝났고 작업이 돈다
  : r.failed ? "실패" : "";

const isWaiting = (r: RoomRow) => r.activity === "Approval";
const isRunning = (r: RoomRow) => r.activity === "Busy";
/** 상태 글의 색 이름 (글이 있을 때만). */
export const stateTone = (r: RoomRow) => (isWaiting(r) ? "warn" : isRunning(r) ? "run" : r.background > 0 ? "rest" : "err");
const rowTone = { warn: " waits", run: " runs", rest: " rests", err: "" };
const count = (n: number) => (n > 99 ? "99+" : String(n));

interface ListProps {
  rooms: RoomRow[] | null; error: string | null; side: SideJson | null; limits: LimitsJson | null; current: string | null;
  company: boolean; onCompany: (on: boolean) => void; search: RefObject<HTMLInputElement | null>; query: string; onQuery: (text: string) => void;
  onPick: (id: string, line?: number) => void; onHide: () => void; onReload: () => void; go: Go;
}

export function RoomList(p: ListProps) {
  const { rooms, side, current, go, query, onQuery: setQuery } = p;
  const [picking, setPicking] = useState<ReadonlySet<string> | null>(null); // "고르기" 중이면 고른 방들
  const [moving, setMoving] = useState(false); // 고른 방을 휴지통에 넣는 중
  const searching = query.trim() !== "";
  const waiting = rooms?.filter(isWaiting).length ?? 0;
  const [renaming, setRenaming] = useState<{ id: string; rooms?: RoomRow[] } | null>(null); // 이름을 바꾸는 동안 목록은 그때 그대로 — 차례가 바뀌면 쓰던 칸이 초점을 잃어 저장된다
  if (renaming && !renaming.rooms) setRenaming({ ...renaming, rooms: rooms! });
  const [renamed, setRenamed] = useState<{ id: string; title: string; before: RoomRow[] } | null>(null); // 저장한 이름 — 새 목록이 올 때까지 옛 이름이 보이지 않게
  const listed = renaming?.rooms ?? (renamed && rooms === renamed.before ? rooms.map((r) => (r.id === renamed.id ? { ...r, title: renamed.title } : r)) : rooms);
  const link = inApp(go);
  const keys = useKeys();
  const menus = use(MenuContext);
  const tell = (e: unknown) => alert(`하지 못했어요 — ${errorText(e)}`);
  const onMenu = (e: MouseEvent, r: RoomRow, sub: boolean) => menus.open(e, [
    !phone && { name: "작업 폴더 열기", run: () => launch(r.id, "work") },
    !phone && menus.terminal && { name: "터미널 열기", run: () => launch(r.id, "terminal") },
    !phone && { name: "폴더 경로 복사", run: () => copyFolder(r.id, "work") },
    "-",
    !sub && { name: r.pinned ? "고정 해제" : "고정", run: () => void pinRoom(r, !r.pinned, p.onReload) },
    { name: "이름 바꾸기", run: () => setRenaming({ id: r.id }) },
    !phone && !r.codex && { name: "방 복제 (갈래)", run: () => void forkRoom(r.id, `"${r.title}" 방의 대화`).then((id) => { if (id) { p.onPick(id); p.onReload(); } }, tell) },
    !phone && { name: "Markdown 내보내기", run: () => download(roomUrl(r.id, "Export")) },
    "-",
    !phone && { name: "휴지통으로", run: () => void trashRoom(r.id, `"${r.title}" 방`).then((done) => { if (done) { if (location.pathname === roomPage(r.id)) go("/"); p.onReload(); } }, tell) },
  ]);
  const onFolderMenu = (e: MouseEvent, r: RoomRow) => menus.open(e, [
    { name: "이 폴더로 새 방", run: () => go(`/?workspace=${encodeURIComponent(r.workspace)}`) },
    "-",
    !phone && { name: "폴더 열기", run: () => launch(r.id, "root") },
    !phone && { name: "폴더 경로 복사", run: () => copyFolder(r.id, "root") },
  ]);
  const toggle = (id: string) => setPicking((now) => {
    const next = new Set(now);
    if (!next.delete(id)) next.add(id);
    return next;
  });
  return (
    <nav className="sidebar" aria-label="방 목록">
      <div className="side-head">
        <a className="brand" href="/" onClick={link}>{appName}</a>{waiting > 0 && <span className="r-badge">기다림 {waiting}</span>}
        <a className="btn push new-room" href={newRoomPage} onClick={link}><Icon name="plus" size={14} />새 방</a>
        <button type="button" className="btn hide-btn" title={`방 목록 접기${keyHint(keys.rooms)}`} aria-label="방 목록 접기" onClick={p.onHide}><Icon name="sidebar" /></button>
      </div>
      {side?.cliBanner && (phone ? <p className="side-banner warn">{side.cliBanner}</p> : <a className="side-banner warn" href="/Settings#cli" onClick={link}>{side.cliBanner}</a>)}
      {p.limits && <LimitAlerts alerts={p.limits.alerts} />}
      {p.error && <p className="error-line side-error" role="alert">방 목록을 불러오지 못했어요 — {p.error}</p>}
      <input ref={p.search} type="search" className="field search" aria-label="검색" placeholder="방 · 대화 검색" maxLength={100} value={query} onChange={(e) => setQuery(e.target.value)}
        onKeyDown={(e) => { if (e.key === "Escape" && !e.nativeEvent.isComposing) { e.stopPropagation(); setQuery(""); } }} />
      {!!rooms?.length && (picking
        ? <TrashPicked hidden={searching} busy={moving} onBusy={setMoving} rooms={rooms.filter((r) => picking.has(r.id))} onDone={(left) => { setPicking(left.size ? left : null); p.onReload(); }} onCancel={() => setPicking(null)} go={go} />
        : !searching && <div className="list-tools"><span className="muted">방 {rooms.length}개</span>{!phone && <button type="button" className="link push" title="여러 방을 한 번에 휴지통으로 보내기" onClick={() => setPicking(new Set())}>고르기</button>}</div>)}
      {searching ? <SearchHits query={query.trim()} onPick={p.onPick} /> : (
        <div className="rooms">
          {!rooms && !p.error && <p className="muted" role="status">방 목록을 받는 중…</p>}
          {rooms?.length === 0 && <p className="muted">아직 방이 없어요.</p>}
          {listed && <Groups rooms={listed} current={current} picked={picking} locked={moving} onPick={(id) => (picking ? toggle(id) : p.onPick(id))} onPinned={p.onReload}
            renaming={renaming?.id ?? null} onRenamed={(title) => { setRenaming(null); if (title === null) return; if (title) setRenamed({ id: renaming!.id, title, before: rooms! }); p.onReload(); }} onMenu={onMenu} onFolderMenu={onFolderMenu} />}
        </div>
      )}
      <Limits limits={p.limits} onPick={p.onPick} />
      <div className="side-foot">
        {phone && <Notices />}
        <a href="/?schedule=1" title="정해 둔 때에 저절로 하는 일" onClick={link}><Icon name="clock" size={14} />예약</a>
        <a href="/?todos=1" title="지휘자들이 부탁해 둔 일 모두 보기" onClick={link}><Icon name="todos" size={14} />부탁한 일</a>
        <a href="/Runs" title="외부 에이전트 실행 · 지휘자 판정 · Claude 세션" onClick={link}><Icon name="runs" size={14} />기록</a>
        {phone && side?.rebuild && <Rebuild {...side.rebuild} />}
        {!phone && <a href="/?trash=1" title="휴지통 · 30일 뒤 지워요" onClick={link}><Icon name="trash" size={14} />휴지통{side ? ` ${side.trash}` : ""}</a>}
        {!phone && <a href="/Settings" onClick={link}><Icon name="settings" size={14} />설정</a>}
        <label className="push" title="지휘자 표정 · 스티커를 숨겨요 (이 브라우저만)">회사 <input type="checkbox" role="switch" className="switch" aria-label="회사 모드" checked={p.company} onChange={(e) => p.onCompany(e.target.checked)} /></label>
      </div>
    </nav>
  );
}

interface ItemProps {
  current: string | null; picked: ReadonlySet<string> | null; locked: boolean; renaming: string | null;
  onPick: (id: string) => void; onPinned: () => void; onRenamed: (title: string | null) => void; onMenu: (e: MouseEvent, r: RoomRow, sub: boolean) => void;
}

/** 링크를 누른 것처럼 내려받는다. */
function download(url: string) {
  const a = document.createElement("a");
  a.href = url;
  a.download = "";
  a.click();
}

/** 총괄 방과 그 아래 하위 방들. 총괄 방이 목록에 없으면(휴지통) 하위 방은 제자리에. 차례는 가족 중 가장 최근 것 (받은 목록이 최근 순). */
function families(rooms: RoomRow[]) {
  const byId = new Map(rooms.map((r) => [r.id, r]));
  const tops = new Map<string, { top: RoomRow; subs: RoomRow[] }>();
  for (const r of rooms) {
    const lead = r.lead ? byId.get(r.lead) : undefined;
    const top = lead && !lead.lead ? lead : r;
    if (!tops.has(top.id)) tops.set(top.id, { top, subs: [] });
    if (top !== r) tops.get(top.id)!.subs.push(r);
  }
  return [...tops.values()];
}

const flip = (id: string) => (now: ReadonlySet<string>) => { const next = new Set(now); if (!next.delete(id)) next.add(id); return next; };

const pinsKey = ":pins"; // 작업 폴더 이름에는 ':'이 들어가지 못한다

/** 일을 끝냈다고 보고하고 쉬는 작업방 — 접어 둔다. */
const isFinished = (r: RoomRow) => r.finished && !stateText(r);

/** 맨 위에 고정한 방, 그 아래 작업 폴더별 묶음 — 프로젝트가 먼저, 하위 방은 총괄 방의 자리에. 고정한 방이 없고 폴더가 하나면 묶음 제목이 없다. 접어도 기다리는 방과 지금 방은 남긴다. */
function Groups({ rooms, onFolderMenu, ...item }: { rooms: RoomRow[]; onFolderMenu: (e: MouseEvent, r: RoomRow) => void } & ItemProps) {
  const [closed, setClosed] = useStoredSet("hbchat.wsClosed");
  const [folded, setFolded] = useStoredSet("hbchat.subsClosed"); // 하위 방을 접은 총괄 방
  const [finishedOpen, setFinishedOpen] = useStoredSet("hbchat.finishedOpen"); // 끝난 작업방을 편 프로젝트
  const groups = new Map<string, ReturnType<typeof families>>(); // 받은 목록이 최근 순이라 묶음도 최근 순
  const all = families(rooms);
  const pins = all.filter((f) => f.top.pinned);
  if (pins.length > 0) groups.set(pinsKey, pins);
  for (const f of all) if (!f.top.pinned) groups.set(f.top.workspace.toLowerCase(), [...(groups.get(f.top.workspace.toLowerCase()) ?? []), f]);
  const projects = new Map(all.filter((f) => f.top.project).map((f) => [f.top.workspace.toLowerCase(), f.top]));
  const draw = (list: ReturnType<typeof families>, shut: boolean) => [...list].sort((a, b) => Number(b.top.project) - Number(a.top.project)).map(({ top, subs: all }) => {
    const finished = top.project ? all.filter(isFinished) : [];
    const subs = all.filter((r) => !finished.includes(r));
    const closed = folded.has(top.id);
    const waiting = subs.filter(isWaiting).length;
    const running = subs.filter(isRunning).length;
    const stays = (r: RoomRow) => isWaiting(r) || r.id === item.current;
    return (
      <Fragment key={top.id}>
        {(!shut || stays(top)) && <Room r={top} {...item} />}
        {!shut && subs.length > 0 && (
          <button type="button" className="sub-head" data-subs={top.id} aria-expanded={!closed} onClick={() => setFolded(flip(top.id))}>
            <Icon name={closed ? "chevronRight" : "chevronDown"} size={13} />{top.project ? "작업방" : "하위 방"} {subs.length}{waiting > 0 && <span className="warn-text">답 기다림 {waiting}</span>}{running > 0 && <span className="run-text">실행 중 {running}</span>}
          </button>
        )}
        {subs.filter((r) => !(shut || closed) || stays(r)).map((r) => <Room key={r.id} r={r} sub {...item} />)}
        {!shut && finished.length > 0 && (
          <button type="button" className="sub-head" data-finished={top.id} aria-expanded={finishedOpen.has(top.id)} onClick={() => setFinishedOpen(flip(top.id))}>
            <Icon name={finishedOpen.has(top.id) ? "chevronDown" : "chevronRight"} size={13} />끝난 작업방 {finished.length}
          </button>
        )}
        {finished.filter((r) => (!shut && finishedOpen.has(top.id)) || stays(r)).map((r) => <Room key={r.id} r={r} sub {...item} />)}
      </Fragment>
    );
  });
  if (groups.size <= 1 && pins.length === 0) return [...groups.values()].flatMap((list) => draw(list, false));
  return [...groups].map(([key, fams]) => {
    const list = fams.flatMap((f) => [f.top, ...f.subs]);
    const shut = closed.has(key);
    const waiting = list.filter(isWaiting).length;
    const running = list.filter(isRunning).length;
    const unread = list.reduce((n, r) => n + r.unread, 0);
    const name = key === pinsKey ? "고정" : fams[0]!.top.workspace;
    const project = item.picked ? undefined : projects.get(key); // 고르는 중에는 방을 옮기지 않는다
    const chevron = <Icon name={shut ? "chevronRight" : "chevronDown"} size={13} />;
    const rest = (
      <>
        <span className="muted">({list.length})</span>
        {waiting > 0 && <span className="warn-text">답 기다림 {waiting}</span>}
        {running > 0 && <span className="run-text">실행 중 {running}</span>}
        {unread > 0 && <span className="r-badge push" title="안 읽은 지휘자 말">{count(unread)}</span>}
      </>
    );
    const menu = key === pinsKey ? undefined : (e: MouseEvent) => onFolderMenu(e, fams[0]!.top);
    return (
      <section key={key} className={key === pinsKey ? "ws pins" : "ws"} data-ws={key}>
        {project ? (
          <div className="ws-head has-project" onContextMenu={menu}>
            <button type="button" className="ws-fold" aria-expanded={!shut} aria-label={`${name} 묶음 ${shut ? "펴기" : "접기"}`} onClick={() => setClosed(flip(key))}>{chevron}</button>
            <a href={roomPage(project.id)} title={`${name} 프로젝트 열기`} onClick={inApp(() => item.onPick(project.id))}><span className="cut">{name}</span>{rest}</a>
          </div>
        ) : <button type="button" className="ws-head" aria-expanded={!shut} onClick={() => setClosed(flip(key))} onContextMenu={menu}>{chevron}<span className="cut">{name}</span>{rest}</button>}
        {draw(fams, shut)}
      </section>
    );
  });
}

function Room({ r, sub = false, current, picked, locked, renaming, onPick, onPinned, onRenamed, onMenu }: { r: RoomRow; sub?: boolean } & ItemProps) {
  const state = stateText(r);
  const face = (
    <span className="av">
      {r.faceUrl ? <img src={r.faceUrl} alt="" /> : [...r.title][0]}
      {state && <i className={`dot ${stateTone(r)}`} />}
    </span>
  );
  const inner = (
    <>
      {face}
      <span className="r-meta">
        <span className="r-top"><span className="r-name">{r.title}</span>{r.project && <span className="badge">프로젝트</span>}{r.unread > 0 && <span className="r-badge" title="안 읽은 지휘자 말">{count(r.unread)}</span>}<time className="r-time" dateTime={r.lastAt}>{listTime(r.lastAt)}</time></span>
        <span className="r-sub">{state && <><span className={`r-state ${stateTone(r)}`}>{state}</span> </>}{r.preview || (!state && "아직 대화 없음")}</span>
        {r.statusLine && <span className={r.needsYou ? "r-line warn-text" : "r-line"} title={r.statusLine}>{r.needsYou && "할 일: "}{r.statusLine}</span>}
      </span>
    </>
  );
  const on = r.id === current;
  const cls = `room${sub ? " sub" : ""}${on ? " on" : ""}${state && rowTone[stateTone(r)]}`;
  if (picked) return <label className={cls} data-room={r.id}><input type="checkbox" aria-label={`${r.title} 고르기`} checked={picked.has(r.id)} disabled={locked} onChange={() => onPick(r.id)} />{inner}</label>;
  if (renaming === r.id) return <div className={cls} data-room={r.id}>{face}<Rename room={r.id} title={r.title} onDone={onRenamed} onError={(text) => alert(`이름을 바꾸지 못했어요 — ${text}`)} /></div>;
  return (
    <div className={r.pinned && !sub ? "room-row pinned" : "room-row"} onContextMenu={(e) => onMenu(e, r, sub)}>
      <a href={roomPage(r.id)} className={cls} aria-current={on ? "page" : undefined} data-room={r.id} onClick={inApp(() => onPick(r.id))}>{inner}</a>
      {!sub && <Pin r={r} onPinned={onPinned} />}
    </div>
  );
}

let pinFocus: string | null = null; // 핀을 누른 방 — 묶음을 옮기면 단추가 새로 그려져 초점이 사라진다

function Pin({ r, onPinned }: { r: RoomRow; onPinned: () => void }) {
  const button = useRef<HTMLButtonElement>(null);
  useEffect(() => {
    if (pinFocus !== r.id) return;
    pinFocus = null;
    if (document.activeElement === document.body) button.current?.focus();
  }, [r.id]);
  const name = r.pinned ? "고정 해제" : "고정";
  return (
    <button ref={button} type="button" className="pin" data-pin={r.id} aria-pressed={r.pinned} aria-label={`${r.title} 고정`} title={`${name} — 목록 맨 위`}
      onClick={(e) => { pinFocus = document.activeElement === e.currentTarget ? r.id : null; void pinRoom(r, !r.pinned, onPinned); }}><Icon name="pin" size={13} /></button>
  );
}

/** 고른 방들을 휴지통으로. 못 넣은 방(실행 중 등)은 까닭과 함께 고른 채로 남긴다. */
function TrashPicked({ rooms, hidden, busy, onBusy, onDone, onCancel, go }: { rooms: RoomRow[]; hidden: boolean; busy: boolean; onBusy: (on: boolean) => void; onDone: (left: ReadonlySet<string>) => void; onCancel: () => void; go: Go }) {
  const [failed, setFailed] = useState<string[]>([]);
  const trash = async () => {
    if (!confirm(`고른 방 ${rooms.length}개를 휴지통에 넣을까요?\n30일 뒤 지워요. 그 전에는 되살릴 수 있고, 세션 기록은 남아요.`)) return;
    onBusy(true);
    const left = new Set<string>();
    const why: string[] = [];
    for (const r of rooms) {
      try { await post(r.id, "Trash", {}); } catch (e) { left.add(r.id); why.push(`${r.title}: ${errorText(e)}`); }
    }
    onBusy(false);
    setFailed(why);
    if (rooms.some((r) => !left.has(r.id) && location.pathname === roomPage(r.id))) go("/"); // 넣는 동안 다른 방으로 갔으면 그대로
    onDone(left);
  };
  return (
    <div className="list-tools picking" hidden={hidden}>
      <button type="button" className="btn danger" disabled={busy || rooms.length === 0} onClick={() => void trash()}>{busy ? "넣는 중…" : `휴지통으로 (${rooms.length})`}</button>
      <button type="button" className="btn" disabled={busy} onClick={onCancel}>그만</button>
      {failed.map((f) => <p key={f} className="error-line" role="alert">{f}</p>)}
    </div>
  );
}
