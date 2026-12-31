import { useState } from "react";
import type { ContextUseJson } from "../api-types";
import { tokens } from "../shared/format";
import { inApp, roomPage, sessionUrl, type Go } from "../shared/nav";
import { useJson } from "../shared/useRoomJson";
import { Fold, percent, Pick, useKeepFresh } from "./parts";

const kinds: Record<string, string> = {
  System: "Claude Code 기본", Mine: "내 지침 · 설정", Mcp: "MCP 도구", Chat: "대화", Files: "파일 읽기 · 찾기", Tools: "명령 · 편집 · 도구", Agents: "에이전트 보고",
};

export const contextUrl = (room: string) => `/Sessions?show=contexts&room=${encodeURIComponent(room)}`;

/** 갈래별 막대. 자동으로 압축되는 곳을 넘긴 방은 전체가 막대에 들어가게 줄인다. */
export const Meter = ({ c }: { c: ContextUseJson }) => (
  <span className="meter ctx-meter" role="img" aria-label={`${percent(c.fill)} 참. ${c.groups.map((g) => `${kinds[g.kind]} ${tokens(g.tokens)}`).join(", ")}`}>
    {c.groups.map((g) => <i key={g.kind} className={`k-${g.kind}`} style={{ width: `${(g.tokens * 100) / Math.max(c.limit, c.total ?? 0)}%` }} />)}
  </span>
);

function ago({ running, at }: ContextUseJson): string {
  if (running) return "지금 도는 중";
  if (!at) return "아직 돌지 않음";
  const minutes = Math.floor((Date.now() - Date.parse(at)) / 60_000);
  return minutes < 1 ? "방금" : minutes < 60 ? `${minutes}분 전` : minutes < 1440 ? `${Math.floor(minutes / 60)}시간 전` : `${Math.floor(minutes / 1440)}일 전`;
}

const orders = [["fill", "채워진 순"], ["at", "최근 활동"]] as const;

/** 최근에 돈 방들의 컨텍스트를 무엇이 채웠는지. room이 있으면 그 방 하나를 자세히. */
export function Contexts({ room, go }: { room: string | null; go: Go }) {
  const { data, error, reload } = useJson<ContextUseJson[]>("/Sessions?handler=ContextsJson", true, 0);
  useKeepFresh(true, reload);
  const [order, setOrder] = useState<"fill" | "at">("fill");
  if (room) return <One key={room} room={room} others={data ?? []} go={go} />;
  const shown = order === "fill" ? data : data?.toSorted((a, b) => Number(b.running) - Number(a.running) || Date.parse(b.at ?? "0") - Date.parse(a.at ?? "0"));
  return (
    <>
      {error && <p className="error-line" role="alert">방 컨텍스트를 받지 못했어요 — {error}</p>}
      {!data && !error && <p className="muted">받는 중…</p>}
      {data && data.length > 1 && <div className="rec-tools"><Pick label="차례" options={orders} value={order} onPick={setOrder} /></div>}
      {data && <p className="muted rec-count">{data.length === 0 ? "최근 24시간 안에 돈 방이 없어요." : `최근 24시간 안에 돈 방 ${data.length}개 · 자동으로 압축되는 곳이 100%`}</p>}
      <ul className="run-list">
        {shown?.map((c) => {
          const top = c.groups.toSorted((a, b) => b.tokens - a.tokens)[0];
          return (
            <li key={c.room} className="run">
              <a className="run-main" href={contextUrl(c.room)} onClick={inApp(go)}>
                <span className="run-head"><b className="run-who">{c.title}</b>{c.heavy && <span className="badge warn">압축 권장</span>}<span className="muted">{c.folder} · {ago(c)}</span></span>
                {c.total == null ? <span className="muted">{c.why}</span> : (
                  <>
                    <Meter c={c} />
                    <span className="run-head"><b>{percent(c.fill)}</b><span className="muted">{tokens(c.total)} / {tokens(c.limit)}</span>{top && <span className="muted push">{kinds[top.kind]} {tokens(top.tokens)}</span>}</span>
                  </>
                )}
              </a>
            </li>
          );
        })}
      </ul>
    </>
  );
}

function One({ room, others, go }: { room: string; others: ContextUseJson[]; go: Go }) {
  const { data: c, error, reload } = useJson<ContextUseJson>(`/Sessions?handler=ContextJson&room=${encodeURIComponent(room)}`, true, 0);
  useKeepFresh(true, reload);
  const [all, setAll] = useState(false);
  const items = c?.groups.filter((g) => g.kind !== "System").flatMap((g) => g.items) ?? []; // 딸려 온 것은 줄일 수 없다
  const biggest = items.toSorted((a, b) => b.tokens - a.tokens)[0];
  return (
    <article className="call">
      <p><a href="/Sessions?show=contexts" onClick={inApp(go)}>← 방 컨텍스트</a></p>
      {others.some((o) => o.room !== room) && (
        <nav className="call-steps ctx-rooms" aria-label="다른 활성 방">
          {others.map((o) => <a key={o.room} href={contextUrl(o.room)} aria-current={o.room === room ? "page" : undefined} onClick={inApp(go)}>{o.title}{o.total != null && ` ${percent(o.fill)}`}</a>)}
        </nav>
      )}
      {error && !c && <p className="error-line" role="alert">컨텍스트를 받지 못했어요 — {error}</p>}
      {!c && !error && <p className="muted">받는 중…</p>}
      {c && (
        <>
          <h2 className="wrap">{c.title}</h2>
          <p className="muted"><span title={c.dir ?? undefined}>{c.folder}</span> · {ago(c)}</p>
          {c.total == null ? <p>{c.why}</p> : (
            <>
              <p className="ctx-big"><b>{tokens(c.total)}</b> / {tokens(c.limit)} · {percent(c.fill)} {c.heavy && <span className="badge warn">압축 권장</span>}</p>
              <Meter c={c} />
              <ul className="ctx-legend">
                {c.groups.map((g) => <li key={g.kind}><i className={`k-${g.kind}`} aria-hidden="true" />{kinds[g.kind]}<b className="push">{tokens(g.tokens)}</b></li>)}
                <li><i aria-hidden="true" />여유<b className="push">{tokens(Math.max(0, c.limit - c.total))}</b></li>
              </ul>
              {!c.measured && <div className="callout" role="note"><p>방금 압축했어요. 다음 답부터 실제 크기로 보여요.</p></div>}
            </>
          )}
          <p className="ses-more ctx-links"><a href={roomPage(c.room)} onClick={inApp(go)}>방 열기</a><a href={sessionUrl(c.session)} onClick={inApp(go)}>세션 정보</a></p>
          {c.total != null && (biggest || c.saves >= 20_000 || c.unused.length > 0) && (
            <section className="call-part">
              <h3>정리 팁</h3>
              <ul className="ctx-tips wrap">
                {biggest && <li>가장 큰 항목은 <b>{biggest.name}</b>(약 {tokens(biggest.tokens)})이에요.</li>}
                {c.saves >= 20_000 && <li>지금 <code>/compact</code> 하면 약 {tokens(c.saves)}를 비울 수 있어요.</li>}
                {c.unused.length > 0 && <li>압축 뒤로 안 쓴 MCP 서버: {c.unused.slice(0, 6).join(", ")}{c.unused.length > 6 && ` 밖 ${c.unused.length - 6}개`}. 필요 없으면 꺼 두세요.</li>}
              </ul>
            </section>
          )}
          {c.total != null && (
            <section className="call-part">
              <h3>무엇이 채웠나 <button type="button" className="link" onClick={() => setAll(!all)}>{all ? "모두 접기" : "모두 펼치기"}</button></h3>
              {c.groups.map((g) => (
                <Fold key={g.kind + all} open={all} title={<><i className={`ctx-dot k-${g.kind}`} aria-hidden="true" />{kinds[g.kind]}</>} note={`${percent(g.tokens / Math.max(1, c.total!))} · ${tokens(g.tokens)}`}>
                  <ul className="ctx-items">
                    {g.items.map((i) => (
                      <li key={i.name}>
                        <span className="wrap">{i.name}{i.count > 1 && <span className="muted"> ×{i.count}</span>}</span><b>{tokens(i.tokens)}</b>
                        <span className="meter" aria-hidden="true"><i className={`k-${g.kind}`} style={{ width: `${(i.tokens * 100) / Math.max(1, g.items[0]!.tokens)}%` }} /></span>
                      </li>
                    ))}
                    {g.rest > 0 && <li className="muted"><span>그 밖 {g.rest}개</span><b>{tokens(g.restTokens)}</b></li>}
                  </ul>
                </Fold>
              ))}
            </section>
          )}
          {c.total != null && <p className="muted ses-note">총량은 마지막 답의 실제 사용량, 항목별은 글자 수로 어림한 값이에요. 100%는 자동으로 압축되는 곳(약 {tokens(c.limit)})이에요.{c.max != null && ` 모델 최대는 ${tokens(c.max)}예요.`}</p>}
        </>
      )}
    </article>
  );
}
