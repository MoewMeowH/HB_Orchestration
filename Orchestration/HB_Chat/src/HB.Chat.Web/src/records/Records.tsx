import type { RoomRow } from "../api-types";
import { inApp, type Go } from "../shared/nav";
import { RunList } from "./RunList";
import { Sessions } from "./Sessions";
import { Verdicts } from "./Verdicts";

/** id는 상세를 연 호출이나 세션, query는 목록의 거르기나 돌아갈 방 (주소의 ? 뒤). */
export interface RecordsPlace { tab: "runs" | "verdicts" | "sessions"; id: string | null; query: string }

const tabs = [["runs", "실행", "/Runs"], ["verdicts", "판정", "/Verdicts"], ["sessions", "세션", "/Sessions"]] as const;

/** 기록 화면: 외부 에이전트 실행 · 지휘자 판정 · Claude 세션. */
export function Records({ place: { tab, id, query }, rooms, go }: { place: RecordsPlace; rooms: RoomRow[] | null; go: Go }) {
  return (
    <div className="rec">
      <nav className="rec-tabs" aria-label="기록">
        {tabs.map(([id, name, url]) => <a key={id} href={url} aria-current={tab === id ? "page" : undefined} onClick={inApp(go)}>{name}</a>)}
      </nav>
      {tab === "runs" ? <RunList call={id} query={query} rooms={rooms} go={go} /> : tab === "verdicts" ? <Verdicts query={query} go={go} /> : <Sessions id={id} query={query} go={go} />}
    </div>
  );
}
