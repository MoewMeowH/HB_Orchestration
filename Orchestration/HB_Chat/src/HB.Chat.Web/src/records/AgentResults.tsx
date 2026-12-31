import type { AgentResultJson, AgentResultsJson, AgentTextJson } from "../api-types";
import { fullTime, shortTime } from "../shared/format";
import { inApp, sessionUrl, type Go } from "../shared/nav";
import { useJson } from "../shared/useRoomJson";
import { Fact, percent, Pick, useKeepFresh, useKeptPlace } from "./parts";

const periods = [["1", "24시간"], ["7", "7일"], ["30", "30일"], ["0", "전체"]] as const;

/** 검토형 서브에이전트가 지휘자에게 넘긴 글과, 그 글이 서버 기록에 들어갔는지. 원문은 주소의 id로 연다. */
export function AgentResults({ query, go }: { query: string; go: Go }) {
  const place = new URLSearchParams(query);
  const id = place.get("id");
  const [days, agent, missing] = [place.get("days") ?? "30", place.get("agent") ?? "", place.get("missing") === "true"];
  const { box, open } = useKeptPlace(id !== null, go);
  const { data, error, reload } = useJson<AgentResultsJson>(`/Sessions?handler=AgentsJson&days=${encodeURIComponent(days)}&agent=${encodeURIComponent(agent)}&missing=${missing}`, id === null, 0);
  useKeepFresh(id === null, reload);
  const url = (change: { days?: string; agent?: string; missing?: boolean; id?: string }) => {
    const to = { days, agent, missing, ...change };
    const q = new URLSearchParams({ show: "agents" });
    if (to.days !== "30") q.set("days", to.days);
    if (to.agent) q.set("agent", to.agent);
    if (to.missing) q.set("missing", "true");
    if (to.id) q.set("id", to.id);
    return `/Sessions?${q}`;
  };
  const pick = (change: Parameters<typeof url>[0]) => { const to = url(change); history.replaceState(null, "", to); go(to); };
  return (
    <>
      <div ref={box} hidden={id !== null}>
        <div className="rec-tools">
          <Pick label="기간" options={periods} value={days} onPick={(d) => pick({ days: d })} />
          <select className="field" aria-label="검토형" value={agent} onChange={(e) => pick({ agent: e.target.value })}>
            <option value="">모든 검토형</option>
            {(data?.agents ?? (agent ? [agent] : [])).map((a) => <option key={a}>{a}</option>)}
          </select>
          <button type="button" className={missing ? "btn on" : "btn"} aria-pressed={missing} onClick={() => pick({ missing: !missing })}>기록 없음만</button>
        </div>
        {error && <p className="error-line" role="alert">서브에이전트 결과를 받지 못했어요 — {error}</p>}
        {!data && !error && <p className="muted">받는 중…</p>}
        {data && <p className="muted rec-count">결과 {data.results.length.toLocaleString()}개</p>}
        <ul className="run-list">{data?.results.map((r) => <Item key={r.key} r={r} href={url({ id: r.key })} go={open} />)}</ul>
        {data && (
          <div className="muted ses-note">
            <p>기록 없음은 넘긴 글이 외부 실행의 앞선 검토에도, 검토 기록에도 들어가지 않은 것이에요. 필요하면 그 세션에서 지휘자에게 기록해 달라고 하세요.</p>
            <p>보관 {data.kept.toLocaleString()}개{data.unreadable > 0 && ` · 읽지 못한 파일 ${data.unreadable}개`}{data.syncedAt && ` · 마지막 보관 ${fullTime(data.syncedAt)} (새로 ${data.added} · 읽은 기록 ${data.scanned}${data.noResult > 0 ? ` · 결과 없음 ${data.noResult}` : ""})`} · <span className="mono">{data.archive}</span></p>
            {data.errors.map((e, i) => <p key={i} className="error-line">보관하지 못한 것 — {e}</p>)}
          </div>
        )}
      </div>
      {id !== null && <Text key={id} id={id} list={url({})} go={go} />}
    </>
  );
}

const Item = ({ r, href, go }: { r: AgentResultJson; href: string; go: Go }) => (
  <li className="run">
    <a className="run-main" href={href} onClick={inApp(go)}>
      <span className="run-head"><b>{r.agent}</b><span className="muted">{r.at ? shortTime(r.at) : "-"} · {r.folder} · {r.chars.toLocaleString()}자</span></span>
      {r.about && <span className="run-about">{r.about}</span>}
    </a>
    <p className="ses-more"><Recorded r={r} go={go} /></p>
  </li>
);

/** 서버 기록에 들어갔는지. 실행 번호는 누르면 그 실행으로. */
function Recorded({ r, go }: { r: AgentResultJson; go: Go }) {
  const run = r.runId && <a className="mono" href={`/Runs?run=${r.runId}&days=0`} onClick={inApp(go)}>{r.runId}</a>;
  const where = r.via === "selfReview" ? "검토 기록" : "앞선 검토";
  if (r.link === "Exact") return <span>{where}에 그대로 {run}</span>;
  if (r.link === "Near") return <span title="지휘자가 조금 고쳐 넣은 것">{where}에 거의 같음 {percent(r.similarity)} {run}</span>;
  return (
    <span>
      {r.pending ? <span className="badge" title="넘긴 지 1시간이 안 돼 지휘자가 아직 기록하지 않았을 수 있어요">기록 없음 · 진행 중일 수 있음</span> : <span className="badge warn">기록 없음</span>}
      {run && r.similarity > 0 && <span className="muted"> 가장 비슷한 것 {percent(r.similarity)} {run}</span>}
    </span>
  );
}

function Text({ id, list, go }: { id: string; list: string; go: Go }) {
  const { data, error } = useJson<AgentTextJson>(`/Sessions?handler=AgentJson&key=${encodeURIComponent(id)}`, true, 0);
  const r = data?.result;
  return (
    <article className="call">
      <p><a href={list} onClick={inApp(go)}>← 서브에이전트 결과</a></p>
      {error && <p className="error-line" role="alert">결과를 받지 못했어요 — {error}</p>}
      {!data && !error && <p className="muted">받는 중…</p>}
      {data && r && (
        <>
          <h2>{r.agent}</h2>
          {r.about && <p className="wrap">{r.about}</p>}
          <dl className="call-facts">
            <Fact name="넘긴 때">{r.at ? fullTime(r.at) : "-"}</Fact>
            <Fact name="프로젝트"><span title={r.dir ?? undefined}>{r.folder}</span></Fact>
            <Fact name="서버 기록"><Recorded r={r} go={go} /></Fact>
            <Fact name="세션">{r.session ? <a className="mono" href={sessionUrl(r.session)} onClick={inApp(go)}>{r.session}</a> : "-"}</Fact>
            <Fact name="에이전트 ID"><span className="mono">{data.agentId}</span></Fact>
            <Fact name="작업 폴더"><span className="mono">{data.cwd ?? "-"}</span></Fact>
          </dl>
          <pre className="out">{data.text}</pre>
        </>
      )}
    </article>
  );
}
