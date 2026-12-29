import { useEffect, useState } from "react";
import type { RoomTodosJson, UserTodoJson } from "../api-types";
import { RelockMs } from "../chat/RunCmd";
import { dayTime } from "../shared/format";
import { phone } from "../shared/nav";
import { useAction } from "../shared/useAction";
import { useRoomJson } from "../shared/useRoomJson";
import type { Subscribe } from "./live";

/** 다시 받을 때: 목록이 바뀜 · 명령이 시작되고 끝남(▶를 잠근다) · 다시 붙음. */
const changedBy: ReadonlySet<string> = new Set(["todos", "shell-start", "shell-end", "snapshot"]);

/** 이 방의 부탁한 일. 탭을 열지 않아도 아이콘에 남은 수를 보이려고 곁칸이 받는다. */
export function useTodos(room: string, active: boolean, refresh: number, subscribe: Subscribe) {
  const got = useRoomJson<RoomTodosJson>(room, "TodosJson", active, refresh);
  const { reload } = got;
  useEffect(() => subscribe((ev) => { if (changedBy.has(ev.kind)) reload(); }), [subscribe, reload]);
  return got;
}

/** 곁칸 탭: 이 방의 지휘자가 부탁한 일. */
export function Todos({ room, todos: { data, error, reload } }: { room: string; todos: ReturnType<typeof useTodos> }) {
  if (!data) return <div className="scroll">{error ? <p className="error-line" role="alert">부탁한 일을 받지 못했어요 — {error}</p> : <p className="muted">받는 중…</p>}</div>;
  return (
    <div className="scroll">
      <TodoLoadError text={data.loadError} />
      {error && <p className="error-line" role="alert">부탁한 일을 받지 못했어요 — {error}</p>}
      {!data.loadError && (data.left.length > 0 ? <p className="muted">{data.left.length}개 남음</p> : <p className="muted">남은 일이 없어요. 지휘자가 직접 해 달라고 부탁한 일이 여기에 남아요.</p>)}
      <TodoItems room={room} left={data.left} closed={data.closed} toTell={data.toTell} shellBusy={data.shellBusy} tellText="다음 말에" onChanged={reload} />
    </div>
  );
}

export const TodoLoadError = ({ text }: { text?: string | null }) =>
  text ? <div className="banner err" role="alert">부탁한 일 파일을 읽지 못했어요 (덮어쓰지 않음): {text}</div> : null;

interface ItemsProps { room: string; left: UserTodoJson[]; closed?: UserTodoJson[]; toTell: number; shellBusy: boolean; tellText: string; onChanged: () => void }

/** 한 방의 항목들과 알리기 띠 — 곁칸과 모두 보기가 같이 쓴다. */
export function TodoItems({ room, left, closed = [], toTell, shellBusy, tellText, onChanged }: ItemsProps) {
  const act = useAction(room);
  const [started, setStarted] = useState<number | null>(null); // 방금 ▶를 누른 것
  const [asking, setAsking] = useState<number | null>(null); // 폰에서 한 번 더 누르기를 기다리는 것
  const send = async (handler: string, fields?: Record<string, string>) => {
    const ok = await act.run(handler, fields);
    onChanged(); // 거절됐어도 — 다른 창에서 바뀌었을 수 있다
    return ok;
  };
  const set = (t: UserTodoJson, state: string) => void send("TodoSet", { todo: String(t.id), state });
  const run = async (t: UserTodoJson) => {
    setAsking(null);
    setStarted(t.id);
    if (await send("TodoRun", { todo: String(t.id) })) await new Promise((done) => setTimeout(done, RelockMs));
    setStarted(null);
  };
  const running = shellBusy || started !== null;
  const runButton = (t: UserTodoJson) => t.running && started !== t.id // 두 번 눌러도 막 시작한 것을 멈추지 않게
    ? <><span className="muted">도는 중</span><button type="button" className="btn" disabled={act.busy} onClick={() => void send("TodoStop", { todo: String(t.id) })}>중지</button></>
    : <button type="button" className={`btn${t.ran ? "" : " primary"}`} disabled={running} onClick={() => (phone ? setAsking(t.id) : void run(t))}
        title={running ? "이 방에서 명령이 돌고 있어요" : "승인 없이 바로 실행하고, 결과를 지휘자에게 보내요"}>{started === t.id ? "도는 중" : t.ran ? "▶ 다시" : "▶ 실행"}</button>;
  return (
    <>
      {act.error && <p className="error-line" role="alert">{act.error}</p>}
      {left.length > 0 && <ul className="todos">{left.map((t) => (
        <li key={t.id} data-todo={t.id}>
          <input type="checkbox" className="todo-box" aria-label={`${t.text} — 했어요`} checked={false} disabled={act.busy} onChange={() => set(t, "done")} />
          <div className="todo-in">
            <div className="todo-text">{t.text}</div>
            {t.command && <div className="todo-cmd">
              <code>{t.command}</code>
              {!phone && runButton(t)}
            </div>}
            {t.moved && <div className="muted">작업 폴더가 다른 방에서 옮겨 온 명령이에요 — 지금은 이 방 폴더에서 돌아요</div>}
            {t.ran && <div className="err todo-ran">{t.ran}</div>}
            {phone && t.command && <div className="todo-run">{asking !== t.id || t.running ? runButton(t) : <>
              <p>PC에서 바로 돌려요. 결과는 지휘자에게 가고, 지휘자가 이어서 일해요.</p>
              <button type="button" className="btn" onClick={() => setAsking(null)}>취소</button>
              <button type="button" className="btn primary" disabled={running} onClick={() => void run(t)}>돌리기</button>
            </>}</div>}
            <div className="todo-foot"><span className="muted">{dayTime(t.at)}</span><button type="button" className="link push" disabled={act.busy} onClick={() => set(t, "skipped")}>안 할래요</button></div>
          </div>
        </li>))}</ul>}
      {toTell > 0 && <div className="todo-tell"><span>체크한 것 {toTell}개는 {tellText} 함께 알려요</span><button type="button" className="btn push" disabled={act.busy} onClick={() => void send("TodoTell")}>지금 알리기</button></div>}
      {closed.length > 0 && <>
        <h3 className="side-h">끝난 것</h3>
        <ul className="todos done">{closed.map((t) => (
          <li key={t.id} data-todo={t.id}>
            <input type="checkbox" className="todo-box" aria-label={`${t.text} — 되돌리기`} title="다시 남은 일로 되돌려요" checked disabled={act.busy} onChange={() => set(t, "left")} />
            <div className="todo-in"><div className="todo-text">{t.text}</div><span className="muted">{t.state === "skipped" && "안 하기로 함 · "}{closedTime(t.closedAt)}</span></div>
          </li>))}</ul>
      </>}
    </>
  );
}

const closedTime = (at?: string | null) => (!at ? "" : Date.now() - Date.parse(at) < 60_000 ? "방금" : dayTime(at));
