import type { VerdictRow, VerdictsJson } from "../api-types";
import { shortTime } from "../shared/format";
import { inApp, type Go } from "../shared/nav";
import { useJson } from "../shared/useRoomJson";
import { callUrl, Fold, percent, Pick, useKeepFresh, VerdictLine } from "./parts";

const periods = [["7", "7일"], ["30", "30일"], ["90", "90일"], ["0", "전체"]] as const;
const few = 12; // 최근 판정에서 먼저 보이는 수

/** 외부 에이전트의 지적을 지휘자가 얼마나 받아들였는지. */
export function Verdicts({ query, go }: { query: string; go: Go }) {
  const days = new URLSearchParams(query).get("days") ?? "30";
  const { data, error, reload } = useJson<VerdictsJson>(`/Verdicts?handler=VerdictsJson&days=${encodeURIComponent(days)}`, true, 0);
  useKeepFresh(true, reload);
  const pick = (d: string) => {
    const to = d === "30" ? "/Verdicts" : `/Verdicts?days=${d}`;
    history.replaceState(null, "", to);
    go(to);
  };
  return (
    <>
      <div className="rec-tools"><Pick label="기간" options={periods} value={days} onPick={pick} /></div>
      {error && <p className="error-line" role="alert">판정 기록을 받지 못했어요 — {error}</p>}
      {!data && !error && <p className="muted">받는 중…</p>}
      {data && <p className="muted rec-count">채택률 <b>{percent(data.rate)}</b> · 판정한 실행 {data.judgedRuns.toLocaleString()} · 판정 없는 실행 {data.unjudgedCount.toLocaleString()}</p>}
      {data && data.agents.length + data.alone.length === 0 && <p className="muted">이 기간에는 판정이 없어요. 지휘자가 외부 에이전트의 답을 보고 남긴 판정이 여기에 모여요.</p>}
      {data && <Shown data={data} go={go} />}
    </>
  );
}

function Shown({ data: { agents, roles, alone, recent, unjudged, unjudgedCount, requests }, go }: { data: VerdictsJson; go: Go }) {
  return (
    <>
      <Rows rows={agents} />
      {recent.length > 0 && (
        <section className="call-part">
          <h3>최근 판정</h3>
          <ul className="verdicts">{recent.slice(0, few).map((v) => <VerdictLine key={v.runId + v.key} v={v} go={go} />)}</ul>
          {recent.length > few && <Fold title="지난 판정 더 보기"><ul className="verdicts">{recent.slice(few).map((v) => <VerdictLine key={v.runId + v.key} v={v} go={go} />)}</ul></Fold>}
        </section>
      )}
      <section className="call-part">
        <h3>자세히</h3>
        {roles.length > 0 && <Fold title="모드 · 역할별"><Rows rows={roles} /></Fold>}
        {alone.length > 0 && (
          <Fold title="지휘자만 찾은 것" note="에이전트가 놓친 것">
            <ul className="rows">{alone.map((r) => <li key={r.key}><b className="mono">{r.key}</b> <span className="muted">지적 {r.findings} · {split(r)}{r.deferred > 0 && ` · 보류 ${r.deferred}`}</span></li>)}</ul>
          </Fold>
        )}
        {(requests.total > 0 || requests.weeks.length > 0) && (
          <Fold title="자료 요청" note={`${requests.total}개${requests.open.length ? ` · 처리 안 함 ${requests.open.length}` : ""}`}>
            <p>보충 {requests.supplied} · 보내지 않음 {requests.declined} · 보류 {requests.deferred}{requests.fromFollowUps > 0 && ` · 보충한 뒤 또 요청 ${requests.fromFollowUps}`}</p>
            <ul className="rows">{requests.open.slice(0, 30).map((o) => <li key={o.runId + o.id}>{o.callId ? <a className="mono" href={callUrl(o.callId)} onClick={inApp(go)}>{o.id}</a> : <span className="mono">{o.id}</span>} <span className="muted">{o.mode}</span> {o.what}</li>)}</ul>
            {requests.weeks.length > 0 && <><h4>주마다 — 리뷰 실행 가운데 자료를 요청한 것</h4>
              <ul className="rows">{requests.weeks.map((w) => <li key={w.weekStart}><b>{w.weekStart.slice(5)} 주</b> <span className="muted">실행 {w.runs}개 중 {w.runsWithRequests}개 ({percent(w.runRate)}) · 요청 {w.requests}</span></li>)}</ul></>}
          </Fold>
        )}
        {unjudgedCount > 0 && (
          <Fold title="판정 없는 실행" note={`${unjudgedCount.toLocaleString()}개`}>
            <ul className="rows">{unjudged.map((u) => <li key={u.runId}><a href={callUrl(u.firstCallId)} onClick={inApp(go)}>{shortTime(u.start)}</a> <span className="mono">{u.mode}</span></li>)}</ul>
            {unjudgedCount > unjudged.length && <p className="muted">그 밖 {(unjudgedCount - unjudged.length).toLocaleString()}개</p>}
          </Fold>
        )}
        <Fold title="채택률 읽는 법">
          <p>채택률 = (채택 + 부분 채택의 절반) ÷ (채택 + 부분 채택 + 기각). 보류와 중복은 빼고 세요. 판정은 지휘자가 하므로 얼마나 정확한지가 아니라 지휘자가 얼마나 받아들였는지예요.</p>
          <p>혼자 찾음은 지휘자가 먼저 한 검토에 없던 채택 · 부분 채택, 놓침은 지휘자만 찾아 채택된 것이 있던 실행에 이 에이전트가 있었던 수예요. 기간은 실행을 시작한 때로 봐요.</p>
        </Fold>
      </section>
    </>
  );
}

const split = (r: VerdictRow) => `채택 ${r.adopted} · 부분 ${r.partial} · 기각 ${r.rejected}`;

const Rows = ({ rows }: { rows: VerdictRow[] }) => (
  <ul className="rates">
    {rows.map((r) => (
      <li key={r.key}>
        <p><b className="cut" title={r.key}>{r.key}</b><b className="push">{percent(r.rate)}</b></p>
        <div className="meter" aria-hidden="true">{([["ok", r.adopted], ["half", r.partial], ["no", r.rejected]] as const).map(([kind, n]) => n > 0 && <i key={kind} className={kind} style={{ flexGrow: n }} />)}</div>
        <p className="muted">{split(r)}</p>
        <p className="muted">혼자 찾음 {r.agentOnlyAdopted} · 놓침 {r.missed}</p>
      </li>
    ))}
  </ul>
);
