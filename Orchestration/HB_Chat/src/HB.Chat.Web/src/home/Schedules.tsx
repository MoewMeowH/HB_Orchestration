import { useEffect, useState } from "react";
import type { HomeJson, OptionJson, RoomRow, ScheduleJson, ScheduleNextJson, ScheduleRunJson, SchedulesJson } from "../api-types";
import { errorText, postPage, type Fields } from "../shared/api";
import { dayTime } from "../shared/format";
import { inApp, phone, roomPage, type Go } from "../shared/nav";
import { useNow } from "../shared/useNow";
import { useJson } from "../shared/useRoomJson";

/** 카드에 바로 보이는 기록 수. */
const Recent = 3;

/** 예약 작업 — 정해 둔 때에 지휘자가 저절로 하는 일. rooms가 바뀌면(예약이 돌고 끝날 때도 신호가 온다) 다시 받는다. */
export function Schedules({ rooms, onRooms, go }: { rooms: RoomRow[] | null; onRooms: () => void; go: Go }) {
  const { data, error, reload } = useJson<SchedulesJson>("/?handler=SchedulesJson", true, 0);
  useEffect(() => { if (rooms) reload(); }, [rooms, reload]);
  const [editing, setEditing] = useState<ScheduleJson | "new" | null>(null);
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState<string | null>(null);
  const act = async (handler: string, fields: Fields) => {
    setBusy(true);
    setFailed(null);
    try { await postPage("/", handler, fields); } catch (e) { setFailed(errorText(e)); }
    setBusy(false);
    reload();
    onRooms();
  };
  if (editing && data) return <Form item={editing === "new" ? null : editing} steps={data.hourSteps} go={go} onClose={() => { setEditing(null); reload(); }} />;
  const items = data?.items ?? [];
  const paused = !!data?.paused;
  return (
    <>
      <div className="sched-top">
        <p className="muted">앱이 켜져 있고 PC가 깨어 있을 때만 돌아요.</p>
        {data && !data.loadError && <>
          {(items.length > 0 || paused) && <button type="button" className="btn" disabled={busy} onClick={() => void act("SchedulePause", { on: String(!paused) })}>{paused ? "다시 켜기" : "모두 멈추기"}</button>}
          <button type="button" className="btn primary" onClick={() => { setFailed(null); setEditing("new"); }}>새 예약</button>
        </>}
      </div>
      {data?.loadError && <div className="banner err" role="alert">예약 파일을 읽지 못해 아무것도 돌지 않아요 (덮어쓰지 않음): {data.loadError}</div>}
      {paused && <div className="banner warn" role="status">{data.fromOtherPc ? "다른 PC에서 쓰던 예약이라 모두 멈춰 뒀어요. 이 PC에서 돌리려면 다시 켜세요." : "모두 멈춰 뒀어요. 새로 시작하지 않고, 이미 도는 것은 끝까지 돌아요."}</div>}
      {(failed ?? error) && <p className="error-line" role="alert">{failed ?? `예약을 받지 못했어요 — ${error}`}</p>}
      {!data && !error && <p className="muted">받는 중…</p>}
      {data && !data.loadError && items.length === 0 && <p className="muted">아직 예약이 없어요. "매일 밤 시험 돌리고 실패만 알려 줘" 같은 일을 맡겨 보세요.</p>}
      <ul className="sched-list">
        {items.map((s) => <Card key={s.id} item={s} paused={paused} busy={busy} act={act} onEdit={() => { setFailed(null); setEditing(s); }} go={go} />)}
      </ul>
    </>
  );
}

function Card({ item: s, paused, busy, act, onEdit, go }: { item: ScheduleJson; paused: boolean; busy: boolean; act: (handler: string, fields: Fields) => Promise<void>; onEdit: () => void; go: Go }) {
  const [all, setAll] = useState(false);
  const running = s.runs.find((r) => r.outcome === "Running");
  const past = s.runs.filter((r) => r !== running);
  const remove = () => {
    if (confirm(`"${s.name}" 예약을 지울까요?\n지난 기록도 지워지고, 조용히 끝난 방은 휴지통으로 가요. 목록에 나온 방은 그대로 남아요.`)) void act("ScheduleDelete", { id: s.id });
  };
  return (
    <li className="card-form sched" data-schedule={s.id}>
      <div className="sched-head">
        <b>{s.name}</b>
        <input type="checkbox" role="switch" className="switch" aria-label={`${s.name} 켜기`} checked={s.on} disabled={busy} onChange={(e) => void act("ScheduleSwitch", { id: s.id, on: String(e.target.checked) })} />
      </div>
      <div className="note sched-meta">
        {s.whenText} · {s.workspace} · {s.levelName} 단계 · {s.model}
        <div>{running ? <Running run={running} go={go} /> : !s.on ? "꺼짐" : paused ? "멈춤" : `다음: ${dayTime(s.nextAt)}`}</div>
      </div>
      {s.problem && <p className="error-line" role="alert">이대로는 돌 수 없어요 — {s.problem}</p>}
      {past.length > 0 && <ul className="sched-runs">{(all ? past : past.slice(0, Recent)).map((r) => <Run key={r.id} run={r} go={go} />)}</ul>}
      <div className="form-end">
        <button type="button" className="btn" disabled={busy || !!running} title="사람이 없는 것으로 치고 지금 돌려요" onClick={() => void act("ScheduleRun", { id: s.id })}>지금 한 번 돌리기</button>
        <button type="button" className="btn" disabled={busy} onClick={onEdit}>고치기</button>
        <button type="button" className="btn danger" disabled={busy || !!running} onClick={remove}>지우기</button>
        {past.length > Recent && <button type="button" className="link push" onClick={() => setAll(!all)}>{all ? "접기" : `지난 기록 ${past.length - Recent}개 더`}</button>}
      </div>
    </li>
  );
}

const Talk = ({ run, go }: { run: ScheduleRunJson; go: Go }) => run.roomId ? <a href={roomPage(run.roomId)} onClick={inApp(go)}>대화 보기</a> : null;

function Running({ run, go }: { run: ScheduleRunJson; go: Go }) {
  const minutes = Math.floor((useNow() - Date.parse(run.at)) / 60_000);
  return <><span className="ok">지금 도는 중{minutes > 0 && ` (${minutes}분째)`}</span> <Talk run={run} go={go} /></>;
}

/** 기록의 앞머리와 색. 이어받음 · 멈춤은 글이 스스로 말한다. */
const outcomes: Record<string, [label: string, tone: string]> = { Quiet: ["조용히 끝남", "ok"], Alert: ["알림", "err"], Failed: ["못 끝냄", "err"], Skipped: ["건너뜀", "warn-text"], Taken: ["", "muted"] };

function Run({ run, go }: { run: ScheduleRunJson; go: Go }) {
  const [label, tone] = outcomes[run.outcome] ?? [run.outcome, "muted"];
  const [first, ...more] = (run.text ?? "").split("\n");
  const head = <span className={tone}>{[label, first].filter(Boolean).join(": ")}{run.times > 1 && ` (이어서 ${run.times}번)`}</span>;
  return (
    <li>
      <span className="muted when">{dayTime(run.at)}</span>
      <div className="what">
        {more.length ? <details><summary>{head}</summary><p className="wrap">{more.join("\n")}</p></details> : head}
        {run.blocked > 0 && <span className="muted"> · 막힌 일 {run.blocked}개</span>}
      </div>
      <Talk run={run} go={go} />
    </li>
  );
}

const Options = ({ list }: { list: OptionJson[] }) => list.map((o) => <option key={o.value} value={o.value}>{o.label}</option>);

/** 월요일부터 (값은 일요일 0). */
const days: [value: number, name: string][] = [[1, "월"], [2, "화"], [3, "수"], [4, "목"], [5, "금"], [6, "토"], [0, "일"]];
const kinds = [["Daily", "매일"], ["Weekly", "요일 고르기"], ["Hours", "몇 시간마다"]] as const;

function Form({ item, steps, go, onClose }: { item: ScheduleJson | null; steps: number[]; go: Go; onClose: () => void }) {
  const { data: home, error, reload } = useJson<HomeJson>("/?handler=HomeJson", true, 0);
  return home ? <Fill item={item} steps={steps} home={home} go={go} onClose={onClose} />
    : <p className="muted">{error ? <>고를 것을 받지 못했어요 — {error} <button type="button" className="link" onClick={reload}>다시</button></> : "받는 중…"}</p>;
}

function Fill({ item, steps, home, go, onClose }: { item: ScheduleJson | null; steps: number[]; home: HomeJson; go: Go; onClose: () => void }) {
  const [v, setV] = useState({
    name: item?.name ?? "", task: item?.task ?? "", notify: item?.notify ?? "",
    kind: item?.kind ?? "Daily", time: item?.time ?? "02:00", days: item?.days ?? [1, 2, 3, 4, 5], hours: String(item?.hours ?? 6),
    workspace: item?.workspace ?? home.workspaces[0]?.name ?? "", level: item?.level ?? "Read", model: item?.model ?? home.defaultModel, effort: item?.effort ?? "",
  });
  const put = (change: Partial<typeof v>) => setV((now) => ({ ...now, ...change }));
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const when: Fields = { kind: v.kind, ...(v.kind === "Hours" ? { hours: v.hours } : { time: v.time }), ...(v.kind === "Weekly" && { days: v.days.map(String) }) };
  const query = new URLSearchParams(Object.entries(when).flatMap(([k, x]) => [x].flat().map((one) => [k, String(one)])));
  const next = useJson<ScheduleNextJson>(`/?handler=ScheduleNextJson&${query}`, true, 0);
  const save = async () => {
    setBusy(true);
    setError(null);
    try {
      await postPage("/", "ScheduleSave", { ...when, id: item?.id ?? "", name: v.name, task: v.task, notify: v.notify, workspace: v.workspace, level: v.level, model: v.model, effort: v.effort });
      onClose();
    } catch (e) {
      setError(errorText(e));
      setBusy(false);
    }
  };
  if (home.workspaces.length === 0) return <p>작업 폴더가 없어요 — {phone ? "PC의 설정" : <a href="/Settings#tab-work" onClick={inApp(go)}>설정</a>}에서 먼저 더하세요.</p>;
  const folderGone = !home.workspaces.some((w) => w.name === v.workspace);
  const modelGone = !home.models.some((m) => m.value === v.model);
  return (
    <form className="card-form sched-form" onSubmit={(e) => { e.preventDefault(); void save(); }}>
      <h2>{item ? "예약 고치기" : "새 예약"}</h2>
      <label><span>이름</span><input className="field" name="name" required maxLength={60} placeholder="밤 시험" value={v.name} onChange={(e) => put({ name: e.target.value })} /></label>
      <label><span>시킬 일</span><textarea className="field" name="task" required rows={4} maxLength={8000} placeholder="시험을 모두 돌리고 결과를 정리해 줘. 코드는 고치지 마." value={v.task} onChange={(e) => put({ task: e.target.value })} /></label>
      <label><span>언제 알릴까요</span><input className="field" name="notify" maxLength={500} placeholder="실패한 시험이 있을 때만" value={v.notify} onChange={(e) => put({ notify: e.target.value })} /></label>
      <p className="form-note muted note">비워 두면 알아야 할 것이 있을 때만 알려요. 못 끝냈을 때는 늘 알려요.</p>
      <fieldset>
        <legend>때</legend>
        <div className="pills">{kinds.map(([kind, name]) => <label key={kind} className={kind === v.kind ? "pill on" : "pill"}><input type="radio" name="kind" value={kind} checked={kind === v.kind} onChange={() => put({ kind })} />{name}</label>)}</div>
      </fieldset>
      <div className="form-note sched-when">
        {v.kind === "Weekly" && <div className="pills" role="group" aria-label="요일">{days.map(([day, name]) => <label key={day} className={v.days.includes(day) ? "pill on" : "pill"}><input type="checkbox" name="days" value={day} checked={v.days.includes(day)} onChange={(e) => put({ days: e.target.checked ? [...v.days, day] : v.days.filter((d) => d !== day) })} />{name}</label>)}</div>}
        {v.kind === "Hours" ? <select className="field" name="hours" aria-label="간격" value={v.hours} onChange={(e) => put({ hours: e.target.value })}>{steps.map((h) => <option key={h} value={h}>{h}시간마다</option>)}</select>
          : <input type="time" className="field" name="time" aria-label="시각" required value={v.time} onChange={(e) => put({ time: e.target.value })} />}
        <span className="note muted" role="status">{next.data?.nextAt ? `다음: ${dayTime(next.data.nextAt)}` : next.data?.error ?? next.error}</span>
      </div>
      <label><span>작업 폴더</span><select className="field" name="workspace" value={v.workspace} onChange={(e) => put({ workspace: e.target.value })}>{folderGone && <option value={v.workspace}>{v.workspace} (없어짐)</option>}{home.workspaces.map((w) => <option key={w.name} value={w.name}>{w.name}</option>)}</select></label>
      <fieldset>
        <legend>권한</legend>
        <div className="pills">{([["Read", "읽기"], ["App", "앱 (명령 · 편집)"]] as const).map(([level, name]) => <label key={level} className={level === v.level ? "pill on" : "pill"}><input type="radio" name="level" value={level} checked={level === v.level} onChange={() => put({ level })} />{name}</label>)}</div>
      </fieldset>
      {v.level === "App"
        ? <p className="form-note note warn-text">밤에는 승인할 사람이 없어요. 명령과 편집은 Claude 자동 판정으로 돌고, 카드가 필요한 일은 바로 거절해요.</p>
        : <p className="form-note note muted">파일을 읽고 정리만 해요. 시험이나 명령을 돌리려면 앱을 고르세요.</p>}
      <label><span>모델</span><select className="field" name="model" value={v.model} onChange={(e) => put({ model: e.target.value })}>{modelGone && <option value={v.model}>{v.model} (없어짐)</option>}<Options list={home.models} /></select></label>
      <label><span>추론 강도</span><select className="field" name="effort" value={v.effort} onChange={(e) => put({ effort: e.target.value })}><Options list={home.efforts} /></select></label>
      {error && <p className="error-line" role="alert">{error}</p>}
      <div className="form-end"><button type="submit" className="btn primary" disabled={busy}>{busy ? "저장하는 중…" : item ? "저장" : "만들기"}</button><button type="button" className="btn" onClick={onClose}>취소</button></div>
    </form>
  );
}
