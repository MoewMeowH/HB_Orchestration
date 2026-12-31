import { Fragment, useEffect, useEffectEvent, useRef, useState } from "react";
import type { SessionChatJson, SessionGuideJson, SessionJson, SessionMessageJson, SessionRunJson } from "../api-types";
import { Html } from "../chat/Body";
import { errorText, getJson } from "../shared/api";
import { clock, fileSize, fullTime, longTime } from "../shared/format";
import { inApp, roomPage, type Go } from "../shared/nav";
import { useJson } from "../shared/useRoomJson";
import { followDocLink } from "../side/docLinks";
import { callUrl, Fact, Fold, usePollWhile } from "./parts";

/** 세션 하나: 이어진 실행 · 불러온 지침 · 대화. 이 앱의 방이면 대화는 그 방에서 본다. */
export function Session({ id, query, list, go }: { id: string; query: string; list: string; go: Go }) {
  const run = new URLSearchParams(query).get("run");
  const url = `/Sessions/${encodeURIComponent(id)}?handler=`;
  const { data: s, error, reload } = useJson<SessionJson>(`${url}DetailJson`, true, 0);
  usePollWhile(!!s && s.unread > 0, s, reload); // 추정 연결은 모든 기록을 읽은 뒤에 정해진다
  return (
    <article className="call ses" onClick={(e) => { if ((e.target as Element).closest(".md")) followDocLink(e, "", () => {}); }}>
      <p><a href={list} onClick={inApp(go)}>← 세션 목록</a></p>
      {error && !s && <p className="error-line" role="alert">세션을 받지 못했어요 — {error}</p>}
      {!s && !error && <p className="muted">받는 중…</p>}
      {s && <Detail s={s} run={run} go={go} />}
      {s && !s.room && <Talk url={`${url}ChatJson`} run={run} settled={s.unread === 0} go={go} />}
    </article>
  );
}

function Detail({ s, run, go }: { s: SessionJson; run: string | null; go: Go }) {
  const lost = s.runs.filter((r) => !r.runId).length;
  const guides = new Set(s.guides.flatMap((g) => g.files.map((f) => f.path.toLowerCase()))).size;
  return (
    <>
      <h2 className="wrap">{s.title}</h2>
      {s.room && <p>이 앱의 방이에요. 대화는 방에서 봐요. <a className="btn" href={roomPage(s.room)} onClick={inApp(go)}>방 열기</a></p>}
      {s.pastRoom && <p className="muted">이 앱의 방에서 답을 되돌리기 전에 쓰던 세션이에요. <a href={roomPage(s.pastRoom)} onClick={inApp(go)}>지금 방 열기</a></p>}
      {s.app && !s.room && <p className="muted">휴지통에 있는 방의 세션이에요.</p>}
      <dl className="call-facts">
        <Fact name="폴더"><span title={s.dir ?? undefined}>{s.folder}</span></Fact>
        <Fact name="시작">{s.startedAt ? longTime(s.startedAt) : "-"}</Fact>
        <Fact name="마지막 기록">{longTime(s.at)}</Fact>
        <Fact name="기록 크기">{fileSize(s.bytes)}</Fact>
        <Fact name="Claude Code">{s.version ?? "-"}</Fact>
        <Fact name="세션 ID"><span className="mono">{s.id}</span></Fact>
      </dl>
      {s.problem && <div className="callout" role="note"><p>알 수 없는 형식이에요 — {s.problem}</p></div>}
      {s.bad > 0 && <div className="callout" role="note"><p>알 수 없는 줄 {s.bad.toLocaleString()}개를 건너뛰었어요 (JSON이 아니거나 모양이 달라요).</p></div>}
      {s.otherId && <div className="callout" role="note"><p>파일 이름과 기록 안의 세션 ID가 달라요 — <span className="mono">{s.otherId}</span></p></div>}
      <Fold title={`이어진 실행 ${s.runCount.toLocaleString()}`} note={lost > 0 && `이어지지 않은 호출 ${lost}`} open={!!s.room}>
        {s.runs.length === 0 && <p className="muted">이 세션에서 부른 외부 실행이 없어요.</p>}
        <ul className="rows">{s.runs.map((r, i) => <Run key={i} r={r} here={r.runId === run && run !== null} go={go} />)}</ul>
        {s.unread > 0 && <p className="muted" role="status">다른 세션 {s.unread.toLocaleString()}개를 더 읽으면 추정으로 이은 실행도 보여요.</p>}
        {s.runs.length > 0 && <p className="muted">확정은 결과에 실행 번호가 적힌 것, 추정은 번호가 없어 같은 폴더 · 모드에서 부른 때와 60초 안에 시작한 실행이 하나뿐인 것, 판정은 이 세션이 판정을 남긴 실행이에요.</p>}
      </Fold>
      <Fold title={`불러온 지침 ${guides}`}>
        {s.guides.length === 0 && <p className="muted">지침을 불러온 기록이 없어요.</p>}
        {s.guides.map((g) => (
          <Fragment key={g.line}>
            <h4>{g.at ? longTime(g.at) : "-"} <span className="muted">기록 {g.line.toLocaleString()}줄</span></h4>
            <ul className="rows">{g.files.map((f, i) => <Guide key={i} f={f} />)}</ul>
          </Fragment>
        ))}
        {s.guides.length > 0 && <p className="muted">크기와 해시는 세션 기록에 남은 내용의 것이에요. 기록은 끝 줄바꿈을 빼고 남기는 것으로 보여, 그것만 다르면 따로 적어요.</p>}
      </Fold>
    </>
  );
}

const Run = ({ r, here, go }: { r: SessionRunJson; here: boolean; go: Go }) => (
  <li className={here ? "hit" : undefined}>
    {r.runId ? (r.callId ? <a className="mono" href={callUrl(r.callId)} onClick={inApp(go)}>{r.runId}</a> : <span className="mono">{r.runId}</span>) : <span className="mono">{r.mode ?? "-"}</span>}
    {" "}<span className={r.sure ? "badge" : "badge warn"}>{r.link}</span>
    {" "}<span className="muted">{[r.runId && r.mode, r.at && fullTime(r.at), r.source ?? (r.at && "결과 없음"), r.runId && !r.callId && "호출 기록 없음"].filter(Boolean).join(" · ")}</span>
  </li>
);

const Guide = ({ f }: { f: SessionGuideJson }) => (
  <li>
    <span className="mono">{f.path}</span>{" "}
    <span className="muted" title={f.sha}>{[f.type, fileSize(f.bytes), f.sha.slice(0, 12)].filter(Boolean).join(" · ")}</span>{" "}
    <span className={f.same == null ? "muted" : f.same ? "ok" : "err"}>{f.same == null ? "지금" : "지금 파일과"} {f.state}</span>
  </li>
);

const step = 100; // 한 번에 더 받는 말 수

/** 대화. 끝의 한 쪽(run이 있으면 그 실행부터)을 먼저 받고, 앞뒤는 보던 것까지 한 번에 다시 받는다. settled는 추정 연결까지 정해졌는지 — 그때 실행이 대화에 끼어든다. */
function Talk({ url, run, settled, go }: { url: string; run: string | null; settled: boolean; go: Go }) {
  const first = run ? `${url}&run=${encodeURIComponent(run)}` : url;
  const { data, error, setData } = useJson<SessionChatJson>(first, true, 0);
  const [failed, setFailed] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const box = useRef<HTMLElement>(null);
  const hasRun = !!data?.messages.some((m) => m.run === run);
  useEffect(() => { if (hasRun && run) box.current!.querySelector(`#run-${CSS.escape(run)}`)?.scrollIntoView({ block: "start" }); }, [hasRun, run]);
  const receive = async (query: string) => {
    setBusy(true);
    setFailed(null);
    try {
      setData(await getJson<SessionChatJson>(query));
    } catch (e) { setFailed(errorText(e)); }
    setBusy(false);
  };
  const range = (from: number, to: number) => void receive(`${url}&from=${from}&take=${to - from}`);
  const [early, setEarly] = useState(!settled); // 연결이 정해지기 전에 받은 대화
  const again = useEffectEvent((had: SessionChatJson) => {
    setEarly(false);
    if (run && !hasRun) void receive(first);
    else range(had.from, had.to === had.total ? had.total + step : had.to);
  });
  useEffect(() => { if (early && settled && data) again(data); }, [early, settled, data]);
  if (error && !data) return <p className="error-line" role="alert">대화를 받지 못했어요 — {error}</p>;
  if (!data) return <p className="muted">대화를 읽는 중…</p>;
  const after = data.total - data.to;
  return (
    <section ref={box} className="call-part" aria-label="대화">
      <h3>대화 {data.total.toLocaleString()}</h3>
      {data.problem && <p className="error-line" role="alert">세션 기록을 읽지 못했어요 — {data.problem}</p>}
      {data.total === 0 && !data.problem && <p className="muted">이 세션에는 보여 줄 대화가 없어요.</p>}
      {data.from > 0 && <More left={data.from} name="앞의 말" busy={busy} onMore={(all) => range(all ? 0 : Math.max(0, data.from - step), data.to)} />}
      <div className="ses-talk">{data.messages.map((m) => <Line key={m.index} m={m} go={go} />)}</div>
      {after > 0 && <More left={after} name="뒤의 말" busy={busy} onMore={(all) => range(data.from, all ? data.total : data.to + step)} />}
      {failed && <p className="error-line" role="alert">더 받지 못했어요 — {failed}</p>}
    </section>
  );
}

const More = ({ left, name, busy, onMore }: { left: number; name: string; busy: boolean; onMore: (all: boolean) => void }) => (
  <p className="ses-pages">
    <button type="button" className="btn" disabled={busy} onClick={() => onMore(false)}>{name} 더 보기</button>
    <button type="button" className="link" disabled={busy} onClick={() => onMore(true)}>남은 {left.toLocaleString()}개 모두</button>
  </p>
);

function Line({ m, go }: { m: SessionMessageJson; go: Go }) {
  const link = m.link && <a href={m.link} onClick={inApp(go)}>{m.linkLabel}</a>;
  return (
    <>
      {m.run && <h4 className="ses-run" id={`run-${m.run}`}>실행 <span className="mono">{m.run}</span>{m.estimated && <> <span className="badge warn" title="시각 · 모드로 추정해 이은 실행">추정</span></>}</h4>}
      {m.tools > 0 && <div className="tools"><span className="chip">도구 {m.tools}개</span></div>}
      {m.role === "system"
        ? <div className="system"><Html className="md body" html={m.html} /> {link}{m.at && <span className="when">{clock(m.at)}</span>}</div>
        : (
          <div className={`msg ${m.role}${m.failed ? " error" : ""}`}>
            <span className="avatar" aria-hidden="true">{m.name.slice(0, 1).toUpperCase()}</span>
            <div className="bubble">
              <div className="who"><b>{m.name}</b>{m.detail && <span className="detail">{m.detail}</span>}{m.at && <span className="when">{fullTime(m.at)}</span>}{link}</div>
              {m.fold ? <details className="long"><summary>펼치기 ({m.chars.toLocaleString()}자)</summary><Html className="md body" html={m.html} /></details> : <Html className="md body" html={m.html} />}
              {m.sticker && <Html className="" html={m.sticker} />}
            </div>
          </div>
        )}
    </>
  );
}
