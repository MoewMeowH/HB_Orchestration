import { useEffect, useLayoutEffect, useRef, useState, type ReactNode } from "react";
import type { RunVerdictJson } from "../api-types";
import { inApp, type Go } from "../shared/nav";
import { useJson } from "../shared/useRoomJson";

export const callUrl = (id: string) => `/Runs/${encodeURIComponent(id)}`;

/** "45.2초" · "3분 12초" */
export function took(ms: number): string {
  const seconds = Math.round(ms / 1000);
  return seconds < 60 ? `${(ms / 1000).toFixed(1)}초` : `${Math.floor(seconds / 60)}분 ${seconds % 60}초`;
}

export const percent = (rate: number | null | undefined) => (rate == null ? "-" : `${Math.round(rate * 100)}%`);

/** 보이는 동안 이따금, 가렸다가 다시 보일 때 새로 받는다 — 외부 실행이 끝난 것은 방 신호로 오지 않는다. */
export function useKeepFresh(active: boolean, reload: () => void) {
  useEffect(() => {
    if (!active) return;
    const again = () => { if (!document.hidden) reload(); };
    const timer = setInterval(again, 30_000);
    document.addEventListener("visibilitychange", again);
    return () => { clearInterval(timer); document.removeEventListener("visibilitychange", again); };
  }, [active, reload]);
}

/** 다 읽지 않은 동안 1초 뒤에 다시 받는다. data는 앞에 받은 것 — 새로 받을 때마다 다시 잰다. 그때 가려져 있었거나 받지 못했으면 5초마다. */
export function usePollWhile(waiting: boolean, data: unknown, reload: () => void) {
  useEffect(() => {
    if (!waiting) return;
    const again = () => { if (!document.hidden) reload(); };
    const [soon, later] = [setTimeout(again, 1000), setInterval(again, 5000)];
    return () => { clearTimeout(soon); clearInterval(later); };
  }, [waiting, data, reload]);
}

/** 상세를 보는 동안 목록을 숨겨 두었다가(box를 단 칸), 돌아오면 보던 자리로. open은 목록에서 상세를 열 때 쓴다. */
export function useKeptPlace(away: boolean, go: Go) {
  const box = useRef<HTMLDivElement>(null);
  const left = useRef(0); // 상세를 열 때 목록이 내려가 있던 만큼
  const page = () => box.current!.closest(".page")!;
  useLayoutEffect(() => { page().scrollTop = away ? 0 : left.current; }, [away]);
  const open: Go = (to) => { left.current = page().scrollTop; go(to); };
  return { box, open };
}

/** 하나를 고르는 단추 줄. */
export function Pick<T extends string>({ label, options, value, onPick }: { label: string; options: readonly (readonly [T, string])[]; value: string; onPick: (value: T) => void }) {
  return (
    <div className="seg" role="group" aria-label={label}>
      {options.map(([id, name]) => <button key={id} type="button" aria-pressed={value === id} onClick={() => onPick(id)}>{name}</button>)}
    </div>
  );
}

/** 접어 두는 칸 (open이면 펴 두고 시작한다). 처음 펼칠 때 내용을 만든다 — 큰 글은 그때 받는다. */
export function Fold({ title, note, open = false, children }: { title: ReactNode; note?: ReactNode; open?: boolean; children: ReactNode }) {
  const [seen, setSeen] = useState(open);
  const [first] = useState(open);
  return (
    <details className="rec-fold" open={first} onToggle={(e) => { if (e.currentTarget.open) setSeen(true); }}>
      <summary><b>{title}</b>{note && <span className="muted"> {note}</span>}</summary>
      {seen && <div className="rec-fold-in">{children}</div>}
    </details>
  );
}

export const Fact = ({ name, children }: { name: string; children: ReactNode }) => <div><dt>{name}</dt><dd>{children}</dd></div>;

/** 서버가 JSON 글로 주는 원문. */
export function Raw({ url }: { url: string }) {
  const { data, error } = useJson<string>(url, true, 0);
  if (error) return <p className="error-line" role="alert">{error}</p>;
  return data === null ? <p className="muted">받는 중…</p> : <pre className="out">{data}</pre>;
}

/** 판정 하나. go가 있으면 눌러서 그 호출을 연다. */
export function VerdictLine({ v, go }: { v: RunVerdictJson; go?: Go }) {
  return (
    <li className="verdict">
      <p><span className={`mark ${v.verdict}`}>{v.label}</span>{v.severity && <span className="sev">{v.severity}</span>} {go && v.callId ? <a href={callUrl(v.callId)} onClick={inApp(go)}>{v.summary}</a> : v.summary}</p>
      {v.reason && <p className="op-why">{v.reason}</p>}
      <p className="muted">{[go && v.mode, v.who ?? "지휘자만 찾음", v.shared && "지휘자도 찾음", v.file].filter(Boolean).join(" · ")}</p>
    </li>
  );
}
