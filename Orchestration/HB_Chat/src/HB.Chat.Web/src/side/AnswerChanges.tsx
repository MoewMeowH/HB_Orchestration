import { useState } from "react";
import type { AnswerDiffJson, AnswerFileJson, TurnChangesJson, DiffLine } from "../api-types";
import { shortTime } from "../shared/format";
import { useRoomJson } from "../shared/useRoomJson";

/** 되돌린 뒤 보낸 말은 같은 줄에 올 수 있어 때도 본다. */
export const sameAnswer = (a: TurnChangesJson, b: TurnChangesJson | null) => a.line === b?.line && a.at === b.at;

/** 변경 탭 맨 위: 저장소 전체를 볼지, 어느 답이 바꾼 것을 볼지. */
export function AnswerPick({ answers, answer, onPick }: { answers: TurnChangesJson[]; answer: TurnChangesJson | undefined; onPick: (answer: TurnChangesJson | null) => void }) {
  return (
    <select className="field answer-pick" aria-label="무엇의 변경을 볼지" value={answer?.line ?? ""} onChange={(e) => onPick(answers.find((a) => String(a.line) === e.target.value) ?? null)}>
      <option value="">저장소 전체</option>
      {answers.toReversed().map((a) => <option key={a.line} value={a.line}>{shortTime(a.at)} {a.ask}</option>)}
    </select>
  );
}

/** 답 하나가 바꾼 파일들. 누르면 줄이 펴진다. 백그라운드 일이 끝나 답이 이어지면 펴 둔 줄도 다시 받는다. */
export function AnswerView({ room, answer, refresh }: { room: string; answer: TurnChangesJson; refresh: number }) {
  const files = answer.files.length;
  return (
    <>
      <p className="changes-sum">
        {files > 0 ? <>이 답이 바꾼 파일 <b>{files}</b></> : "이 답이 쓰기 도구로 바꾼 파일은 없어요."}{answer.hidden > 0 && ` · 숨김 ${answer.hidden}개 (.hbchatignore)`}
      </p>
      {answer.commands > 0 && <p className="muted">명령도 {answer.commands}개 돌렸어요. 명령이 바꾼 파일은 알 수 없어요.</p>}
      {answer.files.map((f) => <File key={f.path} room={room} line={answer.line} f={f} refresh={refresh} />)}
    </>
  );
}

function File({ room, line, f, refresh }: { room: string; line: number; f: AnswerFileJson; refresh: number }) {
  const [open, setOpen] = useState(false);
  const { data, error } = useRoomJson<AnswerDiffJson>(room, `AnswerDiffJson&line=${line}&path=${encodeURIComponent(f.path)}`, open, refresh);
  const name = <span className="path"><bdi>{f.path}</bdi></span>;
  if (f.why) return <div className="f-row plain" title={f.path} data-answer-file={f.path}>{name}<span className="muted why">{f.why}</span></div>;
  return (
    <>
      <button type="button" className="f-row" title={f.path} data-answer-file={f.path} aria-expanded={open} onClick={() => setOpen(!open)}>{name}</button>
      {open && (
        <div className="answer-diff">
          {error ? <p className="error-line" role="alert">줄을 받지 못했어요 — {error}</p> : !data && <p className="muted">줄을 받는 중…</p>}
          {data?.note && <p className="muted">{data.note}</p>}
          {data && data.lines.length > 0 && <Lines path={f.path} lines={data.lines} />}
        </div>
      )}
    </>
  );
}

const Lines = ({ path, lines }: { path: string; lines: DiffLine[] }) => (
  <div className="diff" role="region" aria-label={`${path}에서 바꾼 줄`} tabIndex={0}>
    <div className="diff-in">
      {lines.map((l) => (
        <div key={l.row} className={`dl ${l.kind.toLowerCase()}`}>
          {l.anchored && <><span className="ln">{l.old}</span><span className="ln">{l.new}</span></>}<span className="code">{l.text}</span>
        </div>
      ))}
    </div>
  </div>
);
