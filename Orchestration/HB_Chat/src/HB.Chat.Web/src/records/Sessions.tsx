import { useEffect, useEffectEvent, useState } from "react";
import type { ContextUseJson, McpServerJson, SessionListJson, SessionOfRunJson, SessionRowJson } from "../api-types";
import { fileSize, longTime, shortTime } from "../shared/format";
import { inApp, roomPage, sessionUrl, type Go } from "../shared/nav";
import { useJson } from "../shared/useRoomJson";
import { AgentResults } from "./AgentResults";
import { contextUrl, Contexts, Meter } from "./Contexts";
import { Fold, percent, useKeepFresh, useKeptPlace, usePollWhile } from "./parts";
import { Session } from "./Session";

interface Props { id: string | null; query: string; go: Go }

/** Claude 세션: 목록과 상세, 서브에이전트 결과(?show=agents), 방 컨텍스트(?show=contexts). ?run은 그 실행을 부른 세션 찾기. */
export function Sessions({ id, query, go }: Props) {
  const place = new URLSearchParams(query);
  const run = place.get("run");
  const show = id === null && !run ? place.get("show") ?? "list" : null;
  if (id === null && run) return <FindSession run={run} go={go} />;
  return (
    <>
      {show && <Kinds show={show} go={go} />}
      {show === "agents" ? <AgentResults query={query} go={go} /> : show === "contexts" ? <Contexts room={place.get("room")} go={go} /> : <List id={id} query={query} go={go} />}
    </>
  );
}

function Kinds({ show, go }: { show: string; go: Go }) {
  const { data: missing } = useJson<number>("/Sessions?handler=MissingJson", true, 0);
  const kinds = [["list", "세션", "/Sessions"], ["agents", "서브에이전트 결과", "/Sessions?show=agents"], ["contexts", "방 컨텍스트", "/Sessions?show=contexts"]] as const;
  return (
    <nav className="call-steps" aria-label="볼 것">
      {kinds.map(([id, name, url]) => (
        <a key={id} href={url} aria-current={show === id ? "page" : undefined} onClick={inApp(go)}>
          {name}{id === "agents" && !!missing && <> <span className="badge warn" title="최근 7일에 넘겼는데 서버 기록에 없는 결과">기록 없음 {missing}</span></>}
        </a>
      ))}
    </nav>
  );
}

/** 세션 목록. 기록을 읽는 동안에도 읽은 만큼 보인다. 상세를 보는 동안에는 숨겨 두어 돌아오면 보던 자리가 그대로다. */
function List({ id, query, go }: Props) {
  const away = id !== null;
  const { box, open } = useKeptPlace(away, go);
  const [listed, setListed] = useState(away ? "" : query);
  if (!away && listed !== query) setListed(query);
  const place = new URLSearchParams(listed);
  const [folder, page] = [place.get("folder") ?? "", place.get("p") ?? "1"];
  const { data, error, reload } = useJson<SessionListJson>(`/Sessions?handler=ListJson&folder=${encodeURIComponent(folder)}&p=${encodeURIComponent(page)}`, !away, 0);
  const contexts = useJson<ContextUseJson[]>("/Sessions?handler=ContextsJson", !away, 0);
  const { reload: reloadContexts } = contexts;
  useKeepFresh(!away, reload);
  useKeepFresh(!away, reloadContexts);
  usePollWhile(!away && !!data && (data.unread > 0 || data.sessions.some((s) => s.messages == null)), data, reload);
  const url = (f: string, p: number) => {
    const q = new URLSearchParams();
    if (f) q.set("folder", f);
    if (p > 1) q.set("p", String(p));
    return q.size ? `/Sessions?${q}` : "/Sessions";
  };
  const pick = (f: string) => { const to = url(f, 1); history.replaceState(null, "", to); go(to); };

  return (
    <>
      <div ref={box} hidden={away}>
        {error && <p className="error-line" role="alert">세션 기록을 받지 못했어요 — {error}</p>}
        {!data && !error && <p className="muted">받는 중…</p>}
        {data && <Servers servers={data.servers} />}
        {data?.error && <p className="error-line" role="alert">세션 기록 폴더를 읽지 못했어요 — {data.error}</p>}
        {data && (
          <div className="rec-tools ses-tools">
            <select className="field" aria-label="폴더" value={data.folders.find((f) => f.dir.toLowerCase() === folder.toLowerCase())?.dir ?? folder} onChange={(e) => pick(e.target.value)}>
              <option value="">모든 폴더 ({data.all.toLocaleString()})</option>
              {folder && !data.folders.some((f) => f.dir.toLowerCase() === folder.toLowerCase()) && <option value={folder}>{folder} (0)</option>}
              {data.folders.map((f) => <option key={f.dir} value={f.dir}>{f.name} ({f.count.toLocaleString()}) — {f.dir}</option>)}
            </select>
          </div>
        )}
        {data && (
          <p className="muted rec-count" role="status">
            세션 {data.count.toLocaleString()}개{data.unread > 0 && ` · 기록을 읽는 중 ${(data.all - data.unread).toLocaleString()}/${data.all.toLocaleString()}${folder ? " (더 나올 수 있어요)" : ""}`}
          </p>
        )}
        {data && data.count === 0 && data.unread === 0 && !data.error && <p className="muted">세션 기록이 없어요.</p>}
        <ul className="run-list">{data?.sessions.map((s) => <Row key={s.id} s={s} context={contexts.data?.find((c) => c.session === s.id)} go={open} />)}</ul>
        {data && data.pages > 1 && (
          <nav className="ses-pages" aria-label="쪽">
            {data.page > 1 && <a href={url(folder, data.page - 1)} onClick={inApp(turn)}>← 이전</a>}
            <span className="muted">{data.page} / {data.pages}쪽</span>
            {data.page < data.pages && <a href={url(folder, data.page + 1)} onClick={inApp(turn)}>다음 →</a>}
          </nav>
        )}
        {data && <p className="muted ses-note">Claude Code의 세션 기록을 읽기만 해요 · <span className="mono">{data.root}</span></p>}
      </div>
      {id !== null && <Session key={id} id={id} query={query} list={`/Sessions${listed}`} go={go} />}
    </>
  );

  function turn(to: string) {
    go(to);
    box.current!.closest(".page")!.scrollTop = 0;
  }
}

function Row({ s, context, go }: { s: SessionRowJson; context: ContextUseJson | undefined; go: Go }) {
  const reading = s.messages == null;
  return (
    <li className="run">
      <a className="run-main" href={s.room ? roomPage(s.room) : sessionUrl(s.id)} onClick={inApp(go)}>
        <span className="run-head">
          <b className="run-who">{s.title ?? (reading ? "읽는 중…" : s.id)}</b>
          {s.app && <span className="badge on" title="이 앱의 방이 쓰는 세션">방</span>}
          {s.pastRoom && <span className="badge" title="이 앱의 방에서 답을 되돌리기 전에 쓰던 세션">방의 앞 기록</span>}
          {s.problem && <span className="badge warn" title={s.problem}>알 수 없는 형식</span>}
          {s.estimated > 0 && <span className="badge warn" title="시각 · 모드로 추정해 이은 실행">추정 {s.estimated}</span>}
          {s.contested > 0 && <span className="badge warn" title="같은 실행을 여러 호출이 추정해 잇지 않음">겹침 {s.contested}</span>}
          {s.bad > 0 && <span className="badge warn" title="JSON이 아니거나 모양이 다른 줄">알 수 없는 줄 {s.bad}</span>}
        </span>
        <span className="muted ses-about" title={s.dir ?? undefined}>
          {[s.folder, s.messages != null && `말 ${s.messages.toLocaleString()}`, s.runs != null && `실행 ${s.runs.toLocaleString()}`, reading && fileSize(s.bytes), longTime(s.at)].filter(Boolean).join(" · ")}
        </span>
      </a>
      {(context?.total != null || s.app) && (
        <p className="ses-more">
          {context?.total != null && <a href={contextUrl(context.room)} onClick={inApp(go)}><Meter c={context} />컨텍스트 {percent(context.fill)}{context.heavy && " · 압축 권장"}</a>}
          {s.room && <a className="push" href={sessionUrl(s.id)} onClick={inApp(go)}>세션 정보</a>}
        </p>
      )}
    </li>
  );
}

const oldBuild = "깔려 있는 서버가 더 새 판이에요. 그 세션에서 /mcp로 다시 이으면 새 서버가 떠요.";

function Servers({ servers }: { servers: McpServerJson[] }) {
  const old = servers.filter((s) => s.old).length;
  if (servers.length === 0) return <p className="muted ses-note">떠 있는 MCP 서버가 없어요.</p>;
  const folders = [...new Set(servers.map((s) => s.folder))].map((name) => {
    const n = servers.filter((s) => s.folder === name).length;
    return n > 1 ? `${name} ×${n}` : name;
  });
  return (
    <Fold title={`떠 있는 MCP 서버 ${servers.length}`} note={<>{folders.join(" · ")}{old > 0 && <> <span className="badge warn" title={oldBuild}>이전 빌드 {old}</span></>}</>}>
      <ul className="rows">
        {servers.map((s) => (
          <li key={s.pid}>
            <b title={s.dir ?? undefined}>{s.folder}</b> <span className="muted">PID {s.pid} · 시작 {shortTime(s.startedAt)} · 마지막 활동 {shortTime(s.updatedAt)}{s.runs && ` · ${s.runs}`} · 빌드 {s.build ? longTime(s.build) : "-"}</span>
            {s.old && <> <span className="badge warn" title={oldBuild}>이전 빌드</span></>}
          </li>
        ))}
      </ul>
      {old > 0 && <p className="muted">{oldBuild}</p>}
    </Fold>
  );
}

/** 실행을 부른 세션을 찾아 그 세션으로 간다. 처음에는 기록을 읽느라 걸린다. */
function FindSession({ run, go }: { run: string; go: Go }) {
  const { data, error, reload } = useJson<SessionOfRunJson>(`/Sessions?handler=RunJson&run=${encodeURIComponent(run)}`, true, 0);
  const found = data?.session;
  usePollWhile(!!data && !found && data.unread > 0, data, reload);
  const arrive = useEffectEvent((to: string) => { history.replaceState(null, "", to); go(to); }); // 뒤로 가면 찾는 화면이 아니라 누른 자리로
  useEffect(() => { if (found) arrive(sessionUrl(found, run)); }, [found, run]);
  if (error) return <p className="error-line" role="alert">세션을 찾지 못했어요 — {error}</p>;
  if (!data || found || data.unread > 0) return <p className="muted" role="status">실행 {run}을 부른 세션을 찾는 중…{data && ` ${(data.all - data.unread).toLocaleString()}/${data.all.toLocaleString()}`}</p>;
  return <p>실행 <span className="mono">{run}</span>은 어느 세션에도 이어지지 않았어요. 방금 부른 실행이면 잠시 뒤에 다시 열어 보세요. <a href={`/Runs?run=${encodeURIComponent(run)}&days=0`} onClick={inApp(go)}>실행 보기</a></p>;
}
