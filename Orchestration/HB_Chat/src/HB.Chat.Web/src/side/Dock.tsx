import { useEffect, useImperativeHandle, useRef, useState, type DragEvent, type KeyboardEvent, type PointerEvent, type ReactNode, type Ref } from "react";
import type { TurnChangesJson, RoomInfoJson, RoomRow } from "../api-types";
import type { FileAt } from "../chat/fileRefs";
import type { Spot } from "../chat/Find";
import type { Command } from "../rooms/Palette";
import { Icon } from "../shared/Icons";
import { phone } from "../shared/nav";
import { useStoredFlag, useStoredSet } from "../shared/stored";
import { useMedia } from "../shared/useLive";
import { useRoomJson } from "../shared/useRoomJson";
import { Attachments } from "./Attachments";
import { BrowserTab } from "./BrowserTab";
import { sameAnswer } from "./AnswerChanges";
import { Changes } from "./Changes";
import { Connections } from "./Connections";
import { Docs } from "./Docs";
import { Info } from "./Info";
import type { AskRest, SideLive, Subscribe } from "./live";
import { Runs } from "./Runs";
import { SubRooms } from "./SubRooms";
import { Terminals } from "./Terminals";
import { Todos, useTodos } from "./Todos";

const tabNames = {
  subs: "하위 방", steps: "진행 단계", todos: "부탁한 일", changes: "변경 내용", docs: "문서 (계획서 · 로그)", runs: "외부 실행 기록", files: "첨부 파일",
  term: "터미널", browser: "지휘자 브라우저", mcp: "연결 (MCP · Unity)", info: "방 정보",
};
type Tab = keyof typeof tabNames; // 아이콘 이름이기도 하다
const allTabs = Object.keys(tabNames) as Tab[];
const tabKey = "hbchat.sideTab";
const savedTab = (): Tab => allTabs.find((t) => t === localStorage.getItem(tabKey)) ?? "steps";
const recentKey = "hbchat.sideRecent";
type Recent = [Tab, ...Tab[]];
const first = (t: Tab, rest: Tab[]): Recent => [t, ...rest.filter((r) => r !== t)];
/** 본 탭들, 요즘 것부터. 맨 앞이 지금 고른 탭이다. */
function savedRecent(): Recent {
  let saved: unknown = null;
  try { saved = JSON.parse(localStorage.getItem(recentKey) ?? "null"); } catch { /* 망가진 값은 없는 것으로 */ }
  return first(savedTab(), Array.isArray(saved) ? allTabs.filter((t) => saved.includes(t)).sort((a, b) => saved.indexOf(a) - saved.indexOf(b)) : []);
}

// 위아래 두 칸 (스튜디오)
const splitKey = "hbchat.split";
const splitAtKey = "hbchat.splitAt";
const lowTabs: ReadonlySet<Tab> = new Set<Tab>(["steps", "todos", "term", "browser", "mcp", "info"]); // 처음에 아래 칸인 탭
const dragType = "application/x-hbchat-tab";
const inRange = (at: number) => Math.min(80, Math.max(20, at)); // 위 칸의 몫 (%)

interface DockProps { room: string; commands: Ref<() => Command[]>; open: boolean; railHides: boolean; busy: boolean; refresh: number; live: SideLive; peers: string[]; lead: string; subs: RoomRow[]; onPick: (id: string) => void; askRest: AskRest; subscribe: Subscribe; file: FileAt | null; onFile: (file: FileAt | null) => void; run: { id: string } | null; onRun: (run: { id: string } | null) => void; answers: TurnChangesJson[]; answer: TurnChangesJson | null; onAnswer: (answer: TurnChangesJson | null) => void; onGo: (spot: Spot) => void; onSaved: () => void; onOpen: (open: boolean) => void; onClose: () => void }

/** 곁칸: 본문(한 칸, 또는 위아래 두 칸)과 오른쪽 아이콘 줄. 760px보다 넓으면 닫아도 아이콘 줄이 남는다. 닫거나 다른 탭으로 가도 숨기기만 한다 — 쓰던 글 · 읽던 자리 · 터미널 화면이 남게. 보이는 탭의 것만 서버에서 받는다. */
export function Dock({ room, commands, open, railHides, busy, refresh, live, peers, lead, subs, onPick, askRest, subscribe, file, onFile, run, onRun, answers, answer, onAnswer, onGo, onSaved, onOpen, onClose }: DockProps) {
  const info = useRoomJson<RoomInfoJson>(room, "InfoJson", open || !railHides, `${refresh} ${lead}`); // 브라우저 · 하위 방 아이콘을 보일지도 여기서 온다 — 아이콘 줄이 보이면 받고, 딸린 총괄 방이 바뀌면 다시 받는다
  const todos = useTodos(room, open || !railHides, refresh, subscribe);
  const [recent, setRecent] = useState(savedRecent);
  const picked = recent[0];
  const setPicked = (t: Tab) => setRecent((now) => first(t, now));
  const tabs = allTabs.filter((t) => (t === "term" ? !phone : t === "browser" ? info.data?.runsCommands : t !== "subs" || info.data?.canLead !== false || subs.length > 0)); // 하위 방 아이콘은 맨 위라, 둘 수 없는 방인 것을 안 뒤에 뺀다 (보통 방에서 아래 아이콘이 밀리지 않게)
  const [subsHere, setSubsHere] = useState(false); // 기억한 탭이 "하위 방"이어도, 하위 방이 없는 방에서는 여기서 고른 때만 연다
  if (!subsHere && subs.length > 0) setSubsHere(true);
  const usable = (t: Tab) => tabs.includes(t) && (t !== "subs" || subsHere);
  const tab = usable(picked) ? picked : "steps";

  const [split, setSplit] = useStoredFlag(splitKey, false);
  const fits = useMedia("(min-width: 1240px) and (min-height: 600px)");
  const [moved, setMoved] = useStoredSet("hbchat.movedTabs"); // 처음 자리에서 다른 칸으로 옮긴 탭만
  const placedLow = (t: Tab) => lowTabs.has(t) !== moved.has(t);
  const lopsided = new Set(tabs.filter(usable).map(placedLow)).size < 2; // 다른 방에서 옮긴 배치로는 한 칸이 비는 방 (브라우저 · 하위 방 탭이 없는 방) — 처음 자리로 보인다
  const isLow = (t: Tab) => (lopsided ? lowTabs.has(t) : placedLow(t));
  const other = ([...recent, "steps", "changes", ...tabs] as Tab[]).find((t) => usable(t) && isLow(t) !== isLow(tab)); // 다른 칸에 보일 탭
  const two = split && fits && other !== undefined;
  const upper = two && isLow(tab) ? other : tab;
  const lower = !two ? null : isLow(tab) ? tab : other;
  const isShown = (t: Tab) => t === upper || t === lower;
  const rows = two ? [...tabs.filter((t) => !isLow(t)), ...tabs.filter(isLow)] : tabs; // 아이콘 차례
  const [visited, setVisited] = useState<ReadonlySet<Tab>>(new Set());
  if (open && tabs.some((t) => isShown(t) && !visited.has(t))) setVisited(new Set([...visited, ...tabs.filter(isShown)]));
  const [diff, setDiff] = useState<string | null>(null);
  const [doc, setDoc] = useState<string | null>(null);
  const [shownFile, setShownFile] = useState(file); // 대화에서 파일을 누르면 문서 탭으로
  if (file !== shownFile) { setShownFile(file); if (file) setPicked("docs"); }
  const [shownRun, setShownRun] = useState(run); // 실행 줄을 누르면 외부 실행 탭으로
  if (run !== shownRun) { setShownRun(run); if (run) setPicked("runs"); }
  const [shownAnswer, setShownAnswer] = useState(answer); // 답 아래 "바꾼 파일"을 누르면 변경 탭으로
  if (answer !== shownAnswer) { setShownAnswer(answer); if (answer) { setPicked("changes"); setDiff(null); } }

  const save = (list: Recent) => { setRecent(list); localStorage.setItem(tabKey, list[0]); localStorage.setItem(recentKey, JSON.stringify(list)); };
  const pick = (t: Tab) => { save(first(t, recent)); if (t === "subs") setSubsHere(true); };
  const toggleSplit = () => {
    if (localStorage.getItem(splitKey) === null) save([tab]); // 처음 나누면 다른 칸은 전에 본 탭이 아니라 진행 단계로 시작한다
    setSplit(!split);
  };
  const canMove = (t: Tab) => tabs.some((o) => o !== t && usable(o) && isLow(o) === isLow(t)); // 마지막 탭까지 옮기면 칸이 빈다
  const move = (t: Tab) => {
    if (!canMove(t)) return;
    setMoved((now) => { const next = new Set(lopsided ? [] : now); if (!next.delete(t)) next.add(t); return next; });
    pick(t);
  };
  // 닫혀 있으면 그 탭으로 열고, 열린 탭을 다시 누르면 접는다 (아이콘 줄까지 사라지는 좁은 창은 빼고)
  const press = (t: Tab) => {
    const same = open && isShown(t);
    pick(t);
    if (!open) onOpen(true);
    else if (same && !railHides) onOpen(false);
  };
  const rail = useRef<HTMLDivElement>(null);
  const focusTab = (t: Tab) => rail.current?.querySelector<HTMLElement>(`[data-tab="${t}"]`)?.focus();
  const after = (t: Tab, run: () => void) => () => { run(); onOpen(true); requestAnimationFrame(() => focusTab(t)); }; // 접혀 있던 곁칸이 그려진 뒤
  useImperativeHandle(commands, () => () => [
    ...tabs.map((t) => ({ id: `tab-${t}`, name: `곁칸: ${tabNames[t]} 열기`, icon: t, run: after(t, () => pick(t)) })),
    ...(fits ? [{ id: split ? "join" : "split", name: split ? "곁칸: 한 칸으로 합치기" : "곁칸: 위아래로 나누기", icon: "split" as const, run: after(tab, toggleSplit) }] : []),
    ...(two && open ? tabs.filter((t) => isShown(t) && canMove(t)).map((t) => ({ id: `move-${t}-${isLow(t) ? "up" : "low"}`, name: `곁칸: ${tabNames[t]} ${isLow(t) ? "위" : "아래"} 칸으로 옮기기`, icon: t, run: after(t, () => move(t)) })) : []),
  ]);
  const onKeys = (e: KeyboardEvent) => {
    const at = rows.indexOf(tab);
    const to = { ArrowDown: at + 1, ArrowUp: at - 1, Home: 0, End: -1 }[e.key];
    if (to === undefined) return;
    e.preventDefault();
    const next = rows.at(to % rows.length)!;
    pick(next);
    focusTab(next);
  };
  // 창이 낮으면 아이콘 줄이 구른다 — 고른 탭은 늘 보이게
  useEffect(() => { if (open) rail.current?.querySelector(`[data-tab="${tab}"]`)?.scrollIntoView({ block: "nearest" }); }, [open, tab]);

  // 끌어서 다른 칸으로: 아이콘이나 칸 제목을 잡아 그 칸(본문 · 아이콘 묶음 어느 쪽이든)에 놓는다
  const [drag, setDrag] = useState<{ tab: Tab; over: "up" | "low" | null } | null>(null);
  const dragProps = (t: Tab) => ({
    draggable: two && canMove(t),
    onDragStart: (e: DragEvent) => { e.dataTransfer.setData(dragType, t); e.dataTransfer.effectAllowed = "move"; setDrag({ tab: t, over: null }); },
    onDragEnd: () => setDrag(null),
  });
  const onDragOver = (e: DragEvent<HTMLElement>) => {
    if (!drag) return;
    const line = (e.target as Element).closest(".dock-host, .dock-rail")?.querySelector("[data-line]");
    if (!line) return;
    const low = e.clientY > line.getBoundingClientRect().top;
    const over = low === isLow(drag.tab) ? null : low ? "low" : "up";
    if (over) { e.preventDefault(); e.dataTransfer.dropEffect = "move"; }
    if (over !== drag.over) setDrag({ ...drag, over });
  };
  const onDragLeave = (e: DragEvent<HTMLElement>) => { if (drag?.over && !e.currentTarget.contains(e.relatedTarget as Node | null)) setDrag({ ...drag, over: null }); };
  const onDrop = (e: DragEvent) => {
    if (!drag?.over) return;
    e.preventDefault();
    setDrag(null);
    move(drag.tab);
  };

  // 경계선: 끄는 동안 선만 움직이고 놓을 때 높이를 바꾼다 — 계속 바꾸면 출력 중인 터미널이 맨 아래를 놓친다
  const [at, setAt] = useState(() => inRange(Number(localStorage.getItem(splitAtKey) ?? 50) || 50));
  const saveAt = (next: number) => { const v = Math.round(inRange(next)); setAt(v); localStorage.setItem(splitAtKey, String(v)); };
  const pull = useRef<{ y: number; room: number; at: number } | null>(null); // 잡은 자리, 두 본문의 높이 합, 놓으면 될 몫
  const lineProps = {
    onPointerDown: (e: PointerEvent<HTMLElement>) => {
      if (e.button !== 0) return;
      e.currentTarget.setPointerCapture(e.pointerId);
      const room = [upper, lower].reduce((sum, t) => sum + (document.getElementById(`panel-${t}`)?.offsetHeight ?? 0), 0);
      pull.current = { y: e.clientY, room, at };
    },
    onPointerMove: (e: PointerEvent<HTMLElement>) => {
      const p = pull.current;
      if (!p || !e.currentTarget.hasPointerCapture(e.pointerId)) return; // 끄는 도중 한 칸이 되어 선이 사라졌으면 잡은 것이 남아 있다
      p.at = inRange(at + ((e.clientY - p.y) / p.room) * 100);
      e.currentTarget.style.transform = `translateY(${((p.at - at) / 100) * p.room}px)`;
    },
    onPointerUp: (e: PointerEvent<HTMLElement>) => { if (pull.current && e.currentTarget.hasPointerCapture(e.pointerId)) saveAt(pull.current.at); },
    onLostPointerCapture: (e: PointerEvent<HTMLElement>) => { pull.current = null; e.currentTarget.style.transform = ""; }, // 놓았거나 끊겼거나
    onKeyDown: (e: KeyboardEvent) => {
      const to = { ArrowUp: at - 5, ArrowDown: at + 5, Home: 20, End: 80 }[e.key];
      if (to === undefined) return;
      e.preventDefault();
      saveAt(to);
    },
  };
  const running = live.terminals.filter((t) => t.running).length;
  const waiting = subs.filter((r) => r.activity === "Approval").length;
  /** 아이콘 위의 수 · 점과 그 뜻. 멈춘 턴의 단계는 "하는 중"으로 남아 있어 답하는 동안에만 점을 켠다. */
  const mark = (t: Tab): { text: string; count?: number; dot?: string } | null =>
    t === "subs" && waiting ? { text: `답 기다림 ${waiting}`, count: waiting }
    : t === "term" && running ? { text: `실행 중 ${running}`, count: running }
    : t === "steps" && busy && live.steps.some((s) => s.status === "in_progress") ? { text: "하는 중", dot: "now" }
    : t === "todos" && todos.data?.left.length ? { text: `${todos.data.left.length}개 남음`, count: todos.data.left.length }
    : t === "changes" && peers.length ? { text: `같은 저장소에서 작업 중: ${peers.join(", ")}`, dot: "warn" }
    : t === "browser" && live.browser?.open ? { text: "열림", dot: "on" } : null;
  const panel = (t: Tab): ReactNode => {
    const shown = open && isShown(t);
    const props = { room, shown, refresh };
    switch (t) {
      case "steps": return <Steps live={live} />;
      case "todos": return <Todos room={room} todos={todos} />;
      case "subs": return <SubRooms {...props} rows={subs} inWorktree={!!info.data?.branch} subscribe={subscribe} onPick={onPick} />;
      case "info": return <Info room={room} info={{ ...info, reload: onSaved }} askRest={askRest} />;
      case "runs": return <Runs {...props} open={run} onOpen={onRun} onGo={onGo} />;
      case "files": return <Attachments {...props} />;
      case "docs": return <Docs {...props} open={doc} onOpen={setDoc} file={file} onFile={onFile} />;
      case "changes": return <Changes {...props} open={diff} onOpen={setDiff} onFile={(path) => onFile({ path, line: null })} answers={answers} answer={answer} onAnswer={onAnswer} />;
      case "mcp": return <Connections {...props} askRest={askRest} />;
      case "term": return <Terminals room={room} list={live.terminals} shown={shown} shells={info.data?.shells ?? []} agents={!!info.data?.runsCommands} infoError={info.data ? null : info.error} onRetry={info.reload} subscribe={subscribe} />;
      case "browser": return <BrowserTab {...props} view={live.browser} subscribe={subscribe} />;
    }
  };
  const wide = (isShown("changes") && (diff !== null || answers.some((a) => sameAnswer(a, answer)))) || (isShown("docs") && (doc !== null || file !== null)) || (isShown("runs") && run !== null);
  const size = wide ? " wide" : "";
  const drop = (half: "up" | "low") => (drag?.over === half ? " drop" : "");
  // 두 칸이어도 본문은 모두 한 부모 안에 두고 order로만 자리를 바꾼다 — 부모를 옮기면 터미널 · 브라우저가 새로 붙는다
  const place = (t: Tab) => (!two || !isShown(t) ? undefined : t === upper ? { order: 1, flexGrow: at } : { order: 4, flexGrow: 100 - at });
  return (
    <aside className={`dock-wrap${size}${drag ? " dragging" : ""}`} aria-label="곁칸" hidden={railHides && !open} onDragOver={onDragOver} onDragLeave={onDragLeave} onDrop={onDrop}>
      <div className={`dock-host${size}${two ? " two" : ""}`} hidden={!open}>
        <div className={`dock-head${drop("up")}`}>
          <h2 className="dock-title cut" {...dragProps(upper)}>{tabNames[upper]}</h2>
          <button type="button" className={`btn push split-btn${two ? " on" : ""}`} aria-label="위아래로 나누기" aria-pressed={two} disabled={!fits} title={!fits ? "창이 작아 나눌 수 없어요 (폭 1240 · 높이 600부터)" : split ? "한 칸으로 합치기" : "위아래로 나누기"} onClick={toggleSplit}><Icon name="split" /></button>
          <button type="button" className="btn" aria-label="곁칸 닫기" title="곁칸 닫기 (Esc)" onClick={onClose}><Icon name="x" /></button>
        </div>
        {lower && <div className="dock-line" data-line role="separator" aria-orientation="horizontal" aria-label="위아래 칸 높이" aria-valuemin={20} aria-valuemax={80} aria-valuenow={at} tabIndex={0} title="끌어서 높이 바꾸기" {...lineProps} />}
        {lower && <div className={`dock-head low${drop("low")}`}><h2 className="dock-title cut" {...dragProps(lower)}>{tabNames[lower]}</h2></div>}
        {tabs.map((t) => visited.has(t) && <section key={t} className={`dock-panel${two ? drop(t === upper ? "up" : "low") : ""}`} style={place(t)} role="tabpanel" id={`panel-${t}`} aria-labelledby={`tab-${t}`} hidden={!isShown(t)}>{panel(t)}</section>)}
      </div>
      <div className="dock-rail" role="tablist" aria-orientation="vertical" aria-multiselectable={two || undefined} aria-label="곁칸 탭" ref={rail} onKeyDown={onKeys}>
        {rows.flatMap((t) => {
          const m = mark(t);
          const name = m ? `${tabNames[t]} — ${m.text}` : tabNames[t];
          return [
            two && t === rows.find(isLow) && <hr key="line" data-line role="presentation" />,
            <button key={t} type="button" role="tab" id={`tab-${t}`} data-tab={t} title={name} aria-label={name} aria-controls={`panel-${t}`} aria-selected={open && isShown(t)} aria-expanded={isShown(t) ? open : undefined} tabIndex={t === tab ? 0 : -1} onClick={() => press(t)} {...dragProps(t)}>
              <Icon name={t} size={18} />
              {m?.count && <span className="tab-count">{m.count}</span>}
              {m?.dot && <span className={`tab-dot ${m.dot}`} />}
            </button>,
          ];
        })}
      </div>
    </aside>
  );
}

const stepMarks: Record<string, [ReactNode, string]> = { completed: [<Icon name="check" size={13} />, "끝남"], in_progress: [<Icon name="chevronRight" size={13} />, "하는 중"] };

function Steps({ live }: { live: SideLive }) {
  if (live.steps.length === 0) return <div className="scroll"><p className="muted">지휘자가 작업 단계를 만들면 여기에 보여요.</p></div>;
  return (
    <div className="scroll">
      <p className="muted">{live.steps.filter((s) => s.status === "completed").length} / {live.steps.length} 끝남</p>
      <ol className="steps">
        {live.steps.map((s) => {
          const [mark, name] = stepMarks[s.status] ?? ["○", "남음"];
          return <li key={s.id} className={s.status}><span role="img" aria-label={name}>{mark}</span><span>{s.subject}</span></li>;
        })}
      </ol>
    </div>
  );
}
