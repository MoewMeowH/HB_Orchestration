import { useEffect, useEffectEvent, useState } from "react";
import type { CanaryJson } from "../api-types";
import { useAction } from "../shared/useAction";
import { useRoomJson } from "../shared/useRoomJson";

/** Gemini에 못 묻는 까닭이 카나리를 돌리라는 것인가 (서버 AgyRelay가 쓰는 글). */
export const asksCanary = (why: string | null | undefined) => !!why?.includes("카나리 실행");

/** 카나리를 돌리라는 글 아래의 단추. 폰에서는 설정 화면을 열 수 없어 그 자리에서 돌린다. 이미 통과했으면 아무것도 보이지 않는다. */
export function Canary({ room, onPassed }: { room: string; onPassed?: () => void }) {
  const { data, reload } = useRoomJson<CanaryJson>(room, "CanaryJson", true, 0);
  const { busy, error, run } = useAction(room);
  const [ran, setRan] = useState(false); // 여기서 도는 것을 봤다 — 통과했다는 글은 그때만 보인다
  const going = !!data?.going;
  useEffect(() => {
    if (!going) return;
    setRan(true);
    const timer = setInterval(reload, 5000);
    return () => clearInterval(timer);
  }, [going, reload]);
  const passed = ran && !going && !!data?.passed && !data.needed; // 통과했어도 폴더 읽기만 확인하지 못했으면 이 방에서는 아직 못 묻는다
  const tell = useEffectEvent(() => onPassed?.());
  useEffect(() => { if (passed) tell(); }, [passed]);
  const start = async () => {
    if (await run("Canary")) setRan(true);
    reload(); // 거절됐어도 — 다른 곳에서 돌리고 있을 수 있다
  };
  if (!data || !(data.needed || going || ran)) return null;
  return (
    <div className="note" role="status">
      {going ? <span className="muted">카나리를 돌리고 있어요. 몇 분 걸려요. 이 화면을 떠나도 끝까지 돌아요.</span>
        : passed ? <span className="muted">카나리를 통과했어요. 이제 물을 수 있어요.</span> : <>
          {(ran || !data.passed) && data.text && <p className="err">{data.text}</p>}
          {data.leaked && <p className="err">지금 agy({data.leaked})는 전에 돌린 카나리에서 막은 파일이 읽힌 판이에요. 다시 돌려 통과하면 쓸 수 있게 돼요.</p>}
          <button type="button" className="btn" disabled={busy} onClick={() => void start()}>카나리 돌리기 (몇 분)</button>
        </>}
      {error && <div className="error-line" role="alert">{error}</div>}
    </div>
  );
}
