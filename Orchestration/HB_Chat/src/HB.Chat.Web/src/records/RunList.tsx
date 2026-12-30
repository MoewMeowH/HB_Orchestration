import { useEffect, useEffectEvent, useLayoutEffect, useRef, useState } from "react";
import type { DayTokensJson, RoomRow, RunItemJson, RunListJson, RunStepJson } from "../api-types";
import { shortTime, tokens } from "../shared/format";
import { inApp, type Go } from "../shared/nav";
import { useJson } from "../shared/useRoomJson";
import { Call } from "./Call";
import { callUrl, percent, Pick, took, useKeepFresh } from "./parts";

const periods = [["1", "24시간"], ["7", "7일"], ["30", "30일"], ["0", "전체"]] as const;
const step = 60; // 한 번에 받는 실행 수

interface Filter { days: string; mode: string; provider: string; run: string; q: string; fail: boolean }

function filterIn(query: string): Filter {
  const p = new URLSearchParams(query);
  const text = (name: string) => p.get(name) ?? "";
  return { days: p.get("days") ?? "7", mode: text("mode"), provider: text("provider"), run: text("run"), q: text("q"), fail: p.get("fail") === "true" };
}

/** 기본값이 아닌 것만 주소에 적는다. */
function queryOf(f: Filter): string {
  const p = new URLSearchParams();
  if (f.days !== "7") p.set("days", f.days);
  for (const name of ["mode", "provider", "run", "q"] as const) if (f[name]) p.set(name, f[name]);
  if (f.fail) p.set("fail", "true");
  return p.size ? `?${p}` : "";
}

/** 실행 목록. 상세를 보는 동안에는 숨겨 두어, 돌아오면 거르기와 보던 자리가 그대로다. */
export function RunList({ call, query, rooms, go }: { call: string | null; query: string; rooms: RoomRow[] | null; go: Go }) {
  const [listed, setListed] = useState(call === null ? query : "");
  if (call === null && listed !== query) setListed(query);
  const filter = filterIn(listed);
  const url = queryOf(filter);
  const [more, setMore] = useState({ url, take: step });
  const take = more.url === url ? more.take : step;
  const { data, error, reload } = useJson<RunListJson>(`/Runs?handler=ListJson&days=${encodeURIComponent(filter.days)}&take=${take}${url.replace("?", "&")}`, call === null, 0);
  useKeepFresh(call === null, reload);

  const box = useRef<HTMLDivElement>(null);
  const left = useRef(0); // 상세를 열 때 목록이 내려가 있던 만큼
  const page = () => box.current!.closest(".page")!;
  useLayoutEffect(() => { page().scrollTop = call === null ? left.current : 0; }, [call]);
  const open: Go = (to) => { left.current = page().scrollTop; go(to); };

  const pick = (change: Partial<Filter>) => {
    const to = "/Runs" + queryOf({ ...filter, ...change });
    history.replaceState(null, "", to); // 거르기를 바꿀 때마다 뒤로 가기가 늘지 않게
    go(to);
  };
  const [typed, setTyped] = useState<string | null>(null); // 아직 찾지 않은 글
  const search = useEffectEvent(() => { pick({ q: typed! }); setTyped(null); });
  useEffect(() => {
    if (typed === null || call !== null) return; // 상세를 연 동안 찾으면 목록으로 돌아가 버린다 — 돌아오면 찾는다
    const timer = setTimeout(search, 300);
    return () => clearTimeout(timer);
  }, [typed, call]);
  const narrowed = filter.mode || filter.provider || filter.run || filter.q || filter.fail;

  return (
    <>
      <div ref={box} hidden={call !== null}>
        <div className="rec-tools" role="search">
          <Pick label="기간" options={periods} value={filter.days} onPick={(days) => pick({ days })} />
          <input type="search" className="field grow" aria-label="실행 찾기" placeholder="까닭 · 모델 · 파일 · 답에서 찾기" maxLength={100} value={typed ?? filter.q} onChange={(e) => setTyped(e.target.value)} />
          <Choose label="모드" all="모든 모드" value={filter.mode} options={data?.modes} onPick={(mode) => pick({ mode })} />
          <Choose label="제공사" all="모든 제공사" value={filter.provider} options={data?.providers} onPick={(provider) => pick({ provider })} />
          <button type="button" className={filter.fail ? "btn on" : "btn"} aria-pressed={filter.fail} onClick={() => pick({ fail: !filter.fail })}>실패만</button>
          {filter.run && <button type="button" className="btn on" title="이 실행만 보기를 풀기" onClick={() => pick({ run: "" })}>실행 {filter.run} ✕</button>}
        </div>
        {error && <p className="error-line" role="alert">실행 기록을 받지 못했어요 — {error}</p>}
        {!data && !error && <p className="muted">받는 중…</p>}
        {data && <Totals data={data} />}
        {data && (
          <p className="muted rec-count">실행 {data.count.toLocaleString()}개{narrowed && <> · <button type="button" className="link" onClick={() => { setTyped(null); pick({ mode: "", provider: "", run: "", q: "", fail: false }); }}>조건 지우기</button></>}</p>
        )}
        <ul className="run-list">{data?.runs.map((r) => <Item key={r.steps[0]!.id} r={r} go={open} />)}</ul>
        {data && data.runs.length < data.count && <button type="button" className="btn rec-more" onClick={() => setMore({ url, take: take + step })}>더 보기</button>}
      </div>
      {call !== null && <Call key={call} id={call} query={query} list={`/Runs${url}`} rooms={rooms} go={go} />}
    </>
  );
}

const Choose = ({ label, all, value, options, onPick }: { label: string; all: string; value: string; options: string[] | undefined; onPick: (value: string) => void }) => (
  <select className="field" aria-label={label} value={value} onChange={(e) => onPick(e.target.value)}>
    <option value="">{all}</option>
    {(options ?? (value ? [value] : [])).map((o) => <option key={o}>{o}</option>)}
  </select>
);

function Item({ r, go }: { r: RunItemJson; go: Go }) {
  const [first, ...rest] = r.steps;
  return (
    <li className="run">
      <a className="run-main" href={callUrl(first!.id)} onClick={inApp(go)}>
        <span className="run-head"><b className="mono">{r.mode}</b><span className="muted">{shortTime(r.at)} · {r.project}</span>{r.verdicts > 0 && <span className="badge push">판정 {r.verdicts}</span>}</span>
        {r.text && <span className="run-about">{r.text}</span>}
        {rest.length === 0 && <StepLine s={first!} />}
      </a>
      {rest.length > 0 && <ul>{r.steps.map((s) => <li key={s.id}><a href={callUrl(s.id)} onClick={inApp(go)}><StepLine s={s} /></a></li>)}</ul>}
    </li>
  );
}

function StepLine({ s }: { s: RunStepJson }) {
  const about = s.estimate ? "≈" : "";
  return (
    <span className="run-step">
      <span className="run-who"><b>{s.step != null && `${s.step}. `}{s.agent}</b> <span className="muted">{s.role}</span></span>
      {s.attempts && <span className="badge">시도 {s.attempt}/{s.attempts}</span>}
      {s.warnings > 0 && <span className="badge warn">경고 {s.warnings}</span>}
      <span className="muted push" title={s.estimate ?? undefined}>{(s.in != null || s.out != null) && `${about}${tokens(s.in ?? 0)} → ${about}${tokens(s.out ?? 0)} · `}{took(s.ms)}</span>
      {!s.ok && <span className="err run-bad">실패 — {s.problem}</span>}
    </span>
  );
}

function Totals({ data: { today, totals: t, days } }: { data: RunListJson }) {
  const about = t.estimate ? "≈" : "";
  const good = t.calls === 0 ? null : (t.calls - t.failures) / t.calls;
  return (
    <>
      <dl className="rec-nums">
        <div title={today.estimate ?? undefined}><dt>오늘 토큰</dt><dd>{today.estimate && "≈"}{tokens(today.in + today.out)}</dd><dd className="muted">하루 평균 {tokens(today.weekAverage)}{today.paid > 0 && ` · 구독 밖 ${tokens(today.paid)}`}</dd></div>
        <div><dt>성공률</dt><dd>{good === null ? "-" : `${(good * 100).toFixed(good === 1 ? 0 : 1)}%`}</dd><dd className="muted">호출 {t.calls.toLocaleString()} · 실패 {t.failures.toLocaleString()}</dd></div>
        <div><dt>평균 응답</dt><dd>{t.calls === 0 ? "-" : took(t.averageSeconds * 1000)}</dd><dd className="muted cut" title={t.providers.map((p) => `${p.name} ${p.calls}`).join(" · ")}>{t.providers.map((p) => `${p.name} ${p.calls}`).join(" · ") || "-"}</dd></div>
        <div><dt>캐시에서 읽음</dt><dd>{percent(t.cacheRate)}</dd><dd className="muted">{tokens(t.cached)}</dd></div>
      </dl>
      {days.length > 1 && <Days days={days} />}
      <details className="rec-fold">
        <summary><b>숫자 더 보기</b></summary>
        <p className="rec-fold-in" title={t.estimate ?? undefined}>입력 {about}{t.in.toLocaleString()} · 출력 {about}{t.out.toLocaleString()} (추론 {t.reasoning.toLocaleString()}) · 캐시에 씀 {t.cacheWrite.toLocaleString()} · 캐시 정보 없는 호출 {t.cacheUnknown.toLocaleString()}{t.estimate && ` · ${t.estimate}`}</p>
      </details>
    </>
  );
}

/** 날짜별 토큰. 막대에 대거나 누르면 그날의 수가 위에 보인다. */
function Days({ days }: { days: DayTokensJson[] }) {
  const [at, setAt] = useState<number | null>(null);
  const most = Math.max(1, ...days.map((d) => d.tokens));
  const on = at === null ? undefined : days[at];
  const label = `날짜별 토큰 — 가장 많은 날 ${tokens(most)}`;
  return (
    <figure className="days">
      <figcaption className="muted">{on ? `${on.day} · ${tokens(on.tokens)} · 호출 ${on.calls}` : label}</figcaption>
      <div role="img" aria-label={label} onPointerLeave={(e) => { if (e.pointerType === "mouse") setAt(null); }}>
        {days.map((d, i) => <span key={i} className={i === at ? "on" : undefined} onPointerEnter={() => setAt(i)}><i style={{ height: `${(d.tokens / most) * 100}%` }} /></span>)}
      </div>
      <p className="muted" aria-hidden="true"><span>{days[0]!.day}</span><span>{days.at(-1)!.day}</span></p>
    </figure>
  );
}
