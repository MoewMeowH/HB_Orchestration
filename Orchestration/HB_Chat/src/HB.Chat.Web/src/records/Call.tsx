import { use, type ReactNode } from "react";
import type { CallJson, RoomRow, RunFileJson, RunFileTextJson, WebSearchRecord } from "../api-types";
import { Html } from "../chat/Body";
import { MenuContext } from "../shared/ContextMenu";
import { fileSize, longTime, tokens } from "../shared/format";
import { launchRecord } from "../shared/launch";
import { inApp, phone, roomPage, type Go } from "../shared/nav";
import { useJson } from "../shared/useRoomJson";
import { followDocLink } from "../side/docLinks";
import { Lines } from "../side/FileBody";
import { callUrl, Fold, Raw, took, VerdictLine } from "./parts";

interface Props { id: string; query: string; list: string; rooms: RoomRow[] | null; go: Go }

/** 호출 하나: 답 · 판정이 먼저, 받은 글과 지침은 펼쳐서 본다. 방에서 왔으면(주소의 room) 그 방으로 돌아간다. */
export function Call({ id, query, list, rooms, go }: Props) {
  const { data: c, error } = useJson<CallJson>(`${callUrl(id)}?handler=CallJson`, true, 0);
  const room = new URLSearchParams(query).get("room");
  return (
    <article className="call" onClick={(e) => { if ((e.target as Element).closest(".md")) followDocLink(e, "", () => {}); }}>
      <p>{room ? <a href={roomPage(room)} onClick={inApp(go)}>← {rooms?.find((r) => r.id === room)?.title ?? "방으로"}</a> : <a href={list} onClick={inApp(go)}>← 실행 목록</a>}</p>
      {error && <p className="error-line" role="alert">호출을 받지 못했어요 — {error}</p>}
      {!c && !error && <p className="muted">받는 중…</p>}
      {c && <Detail c={c} query={query} go={go} />}
    </article>
  );
}

function Detail({ c, query, go }: { c: CallJson; query: string; go: Go }) {
  const url = (handler: string) => `${callUrl(c.id)}?handler=${handler}`;
  const about = c.estimate ? "≈" : "";
  const amount = (n: number | null | undefined) => (n == null ? "-" : `${about}${n.toLocaleString()}`);
  return (
    <>
      <h2><span className="mono">{c.mode}</span> {c.step != null && `${c.step}. `}{c.role}</h2>
      <p className="muted wrap">{c.agent} · {c.provider} / {c.model}{c.effort && ` · 추론 ${c.effort}`}</p>
      {c.steps.length > 1 && (
        <nav className="call-steps" aria-label="이 실행의 단계">
          {c.steps.map((s) => <a key={s.id} className={s.ok ? undefined : "bad"} href={callUrl(s.id) + query} aria-current={s.id === c.id ? "page" : undefined} onClick={inApp(go)}>{s.step}. {s.agent}{s.attempts && ` (시도 ${s.attempt})`}</a>)}
        </nav>
      )}
      <dl className="call-facts">
        <Fact name="상태"><span className={c.ok ? "ok" : "err"}>{c.ok ? "성공" : `실패${c.errorKind ? ` (${c.errorKind})` : ""}`}</span>{c.attempts && ` · 시도 ${c.attempt}/${c.attempts}`}</Fact>
        <Fact name="시각">{longTime(c.at)}</Fact>
        <Fact name="걸린 시간">{took(c.ms)}</Fact>
        <Fact name="입력">{amount(c.in)}{c.cached != null && c.in != null && <span className="muted"> 캐시 {tokens(c.cached)}</span>}</Fact>
        <Fact name="출력">{amount(c.out)}{c.reasoning != null && <span className="muted"> 추론 {tokens(c.reasoning)}</span>}</Fact>
        <Fact name="폴더"><span title={c.folder ?? undefined}>{c.project}</span></Fact>
      </dl>
      {c.estimate && <p className="muted">{c.estimate}</p>}
      {c.warnings.length > 0 && <div className="callout" role="note">{c.warnings.map((w, i) => <p key={i}>{w}</p>)}</div>}
      {c.reason && <Part title="부른 까닭"><p className="wrap">{c.reason}</p></Part>}
      <Part title="답">
        {c.note && <p className="muted">{c.note}</p>}
        {c.ok ? <Html className="md body" html={c.html} /> : <pre className="out err">{c.error}</pre>}
        {c.hasRaw && <Fold title="답의 원문"><Raw url={url("Answer")} /></Fold>}
      </Part>
      {c.runId && (
        <Part title="지휘자 판정">
          {c.verdicts.length === 0 && <p className="muted">이 실행에 남긴 판정이 없어요.</p>}
          <ul className="verdicts">{c.verdicts.map((v) => <VerdictLine key={v.key} v={v} />)}</ul>
        </Part>
      )}
      <Part title="주고받은 것">
        {c.ownReviewHtml && <Fold title="지휘자가 먼저 한 검토" note="결과를 보기 전"><Html className="md body" html={c.ownReviewHtml} /></Fold>}
        <Fold title="보낸 요청" note="에이전트가 받은 글 그대로"><Raw url={url("Prompt")} /></Fold>
        <Files title="붙인 코드" files={c.files.filter((f) => f.kind === "context")} url={url} />
        <Files title="관련 파일" files={c.files.filter((f) => f.kind === "files")} url={url} />
        {c.images.length > 0 && (
          <Fold title="보낸 그림" note={`${c.images.length}장`}>
            <div className="call-shots">
              {c.images.map((i) => (
                <figure key={i.index}>
                  {i.shown && <img src={url(`Image&i=${i.index}`)} alt={i.name} loading="lazy" />}
                  <figcaption>{i.name} <span className="muted">{i.detail}</span> <span className={i.same ? "ok" : "err"}>{i.state}</span></figcaption>
                </figure>
              ))}
            </div>
          </Fold>
        )}
        {c.web && <Web web={c.web} />}
        {c.sources.length > 0 && (
          <Fold title="지침 · 설정" note="원문의 해시로 남긴 것">
            {c.sourceErrors.map((e, i) => <p key={i} className="error-line">원문을 저장하지 못했어요 — {e}</p>)}
            {c.sources.map((s) => {
              const facts = [s.sha256?.slice(0, 12), s.bytes != null && fileSize(s.bytes), s.note].filter(Boolean).join(" · ");
              return s.blobAvailable
                ? <Fold key={s.label} title={s.label} note={facts}>{s.path && <p className="muted wrap">{s.path}</p>}<Raw url={url(`Source&sha=${s.sha256}`)} /></Fold>
                : <p key={s.label} className="wrap"><b>{s.label}</b> <span className="muted">{facts}</span></p>;
            })}
          </Fold>
        )}
      </Part>
    </>
  );
}

const Fact = ({ name, children }: { name: string; children: ReactNode }) => <div><dt>{name}</dt><dd>{children}</dd></div>;
const Part = ({ title, children }: { title: string; children: ReactNode }) => <section className="call-part"><h3>{title}</h3>{children}</section>;

function Files({ title, files, url }: { title: string; files: RunFileJson[]; url: (handler: string) => string }) {
  const { rider } = use(MenuContext);
  if (files.length === 0) return null;
  return (
    <Fold title={title} note={`${files.length}개`}>
      <p className="muted">지금 파일의 내용이에요. 보낸 그대로의 글은 보낸 요청에 있어요.</p>
      {files.map((f) => f.why
        ? <p key={f.index} className="wrap"><span className="mono">{f.name}</span> <span className="muted">{f.why}</span></p>
        : (
          <Fold key={f.index} title={<span className="mono">{f.name}</span>}>
            {!phone && rider && <p><button type="button" className="link" onClick={() => launchRecord(url("Launch"), f.kind, f.index)}>Rider로 열기</button></p>}
            <FileText url={url(`FileJson&kind=${f.kind}&i=${f.index}`)} />
          </Fold>
        ))}
    </Fold>
  );
}

function FileText({ url }: { url: string }) {
  const { data, error } = useJson<RunFileTextJson>(url, true, 0);
  if (error) return <p className="error-line" role="alert">{error}</p>;
  if (!data) return <p className="muted">받는 중…</p>;
  const after = data.cut && data.start != null && data.start > data.text.split("\n").length;
  return (
    <>
      {data.cut && <p className="muted">파일이 커서 앞부분만 보여요.{after && ` 보낸 ${data.start}줄은 그 뒤에 있어요.`}</p>}
      <div className="rec-file"><Lines text={data.text} line={after ? null : data.start ?? null} end={data.end ?? undefined} /></div>
    </>
  );
}

function Web({ web }: { web: WebSearchRecord }) {
  const lists: [string, string[]][] = [["찾은 결과에 없는 주소 — 지어냈을 수 있어요", web.unverified], ["답에 적은 주소", web.citations], ["직접 연 페이지", web.opened], ["참고한 주소", web.sources]];
  return (
    <Fold title="웹 검색" note={`${web.calls}번`}>
      {web.queries.length > 0 && <><h4>찾은 말</h4><ul>{web.queries.map((q) => <li key={q}>{q}</li>)}</ul></>}
      {lists.map(([name, urls]) => urls.length > 0 && (
        <div key={name}><h4>{name}</h4><ul>{urls.map((u) => <li key={u}>{/^https?:/i.test(u) ? <a href={u} target="_blank" rel="noopener noreferrer">{u}</a> : u}</li>)}</ul></div>
      ))}
    </Fold>
  );
}
