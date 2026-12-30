import type { RoomRow } from "../api-types";
import { inApp, type Go } from "../shared/nav";
import { RunList } from "./RunList";
import { Verdicts } from "./Verdicts";

/** call은 상세를 연 호출, query는 목록의 거르기나 돌아갈 방 (주소의 ? 뒤). */
export interface RecordsPlace { tab: "runs" | "verdicts"; call: string | null; query: string }

const tabs = [["runs", "실행", "/Runs"], ["verdicts", "판정", "/Verdicts"]] as const;

/** 기록 화면: 외부 에이전트 실행과 지휘자 판정. */
export function Records({ place: { tab, call, query }, rooms, go }: { place: RecordsPlace; rooms: RoomRow[] | null; go: Go }) {
  return (
    <div className="rec">
      <nav className="rec-tabs" aria-label="기록">
        {tabs.map(([id, name, url]) => <a key={id} href={url} aria-current={tab === id ? "page" : undefined} onClick={inApp(go)}>{name}</a>)}
      </nav>
      {tab === "runs" ? <RunList call={call} query={query} rooms={rooms} go={go} /> : <Verdicts query={query} go={go} />}
    </div>
  );
}
