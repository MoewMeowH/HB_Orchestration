import { useEffect } from "react";
import type { AllTodosJson, RoomRow } from "../api-types";
import { inApp, roomPage, type Go } from "../shared/nav";
import { useJson } from "../shared/useRoomJson";
import { TodoItems, TodoLoadError } from "../side/Todos";

/** 모든 방의 남은 부탁과 아직 알리지 않은 것. rooms가 바뀌면(체크 · 명령의 시작과 끝에도 신호가 온다) 다시 받는다. */
export function AllTodos({ rooms, go }: { rooms: RoomRow[] | null; go: Go }) {
  const { data, error, reload } = useJson<AllTodosJson>("/?handler=TodosJson", true, 0);
  useEffect(() => { if (rooms) reload(); }, [rooms, reload]);
  const left = data?.rooms.reduce((sum, r) => sum + r.left.length, 0) ?? 0;
  return (
    <>
      <TodoLoadError text={data?.loadError} />
      {error && <p className="error-line" role="alert">부탁한 일을 받지 못했어요 — {error}</p>}
      {!data && !error && <p className="muted">받는 중…</p>}
      {data && !data.loadError && <p className="muted">{left ? `방 ${data.rooms.filter((r) => r.left.length > 0).length}개 · ${left}개 남음` : "남은 일이 없어요. 지휘자가 직접 해 달라고 부탁한 일이 여기에 모여요."}</p>}
      {data?.rooms.map((r) => (
        <section key={r.id} className="todo-room" data-todo-room={r.id}>
          <div className="todo-head"><h2 title={r.title}>{r.title}</h2><span className="muted">{r.workspace}</span><a className="push" href={roomPage(r.id)} onClick={inApp(go)}>방 열기</a></div>
          <TodoItems room={r.id} left={r.left} toTell={r.toTell} shellBusy={r.shellBusy} tellText="그 방의 다음 말에" onChanged={reload} />
        </section>
      ))}
    </>
  );
}
