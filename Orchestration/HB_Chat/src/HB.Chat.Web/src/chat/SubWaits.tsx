import { useEffect, useRef, useState, type KeyboardEvent } from "react";
import type { RoomRow, SubWaitJson } from "../api-types";
import { CardView } from "../cards/ApprovalCard";
import { useDraft } from "../cards/drafts";
import { ErrorLine } from "../cards/Frame";
import { inApp, mini, roomPage } from "../shared/nav";
import { useStoredFlag, useStoredSet } from "../shared/stored";
import { useAction } from "../shared/useAction";
import { useMedia } from "../shared/useLive";
import { useRoomJson } from "../shared/useRoomJson";
import type { Subscribe } from "../side/live";

const keep = 100; // 치운 답을 이만큼 기억한다

interface Props { room: string; subs: RoomRow[]; refresh: number; subscribe: Subscribe; onPick: (id: string) => void }

/** 사용자를 기다리는 작업방: 승인 · 질문 카드와, 보고 없이 멈춘 답. 답은 총괄을 거치지 않고 그 작업방으로 바로 간다. */
export function SubWaits({ room, subs, refresh, subscribe, onPick }: Props) {
  const { data, error, reload } = useRoomJson<SubWaitJson[]>(room, "SubWaitsJson", true, refresh);
  const ids = subs.map((r) => r.id).sort().join();
  const mine = useRef(new Set<string>());
  useEffect(() => { mine.current = new Set(ids.split(",")); reload(); }, [ids, reload]);
  useEffect(() => {
    let timer: ReturnType<typeof setTimeout> | undefined; // 방 신호는 잦아서 모은다
    const stop = subscribe((ev) => {
      if (ev.kind === "rooms" && ev.text && mine.current.has(ev.text)) timer ??= setTimeout(() => { timer = undefined; reload(); }, 300);
    });
    return () => { stop(); clearTimeout(timer); };
  }, [subscribe, reload]);
  const [open, setOpen] = useStoredFlag(mini ? "hbchat.subwaits.mini" : "hbchat.subwaits", !mini);
  const [hidden, hide] = useStoredSet("hbchat.subwaits.hidden");
  const waits = data?.filter((w) => !w.stopped || !hidden.has(w.stopped.key)) ?? [];
  if (error && !data) return <ErrorLine text={`기다리는 작업방을 받지 못했어요 — ${error}`} />;
  return (
    <>
      <div className="sr-only" role="status">{waits.length > 0 && `작업방이 기다려요: ${waits.map((w) => w.title).join(", ")}`}</div>
      {waits.length > 0 && (
        <section className="sub-waits" aria-label="기다리는 작업방">
          <button type="button" className="sub-waits-head" aria-expanded={open} onClick={() => setOpen(!open)}><span>작업방이 기다려요 <b>{waits.length}</b></span><span>{open ? "접기" : "펴기"}</span></button>
          {open && (
            <ul>{waits.map((w) => (
              <li key={w.id} data-wait={w.id}>
                <div className="sub-waits-top">
                  <a className="link cut" href={roomPage(w.id)} title={`${w.title} 방 열기`} onClick={inApp(() => onPick(w.id))}>{w.title}</a>
                  {w.stopped && <button type="button" className="btn" title="이 답을 여기서 치워요. 방과 대화는 그대로예요" onClick={() => { const { key } = w.stopped!; hide((now) => new Set([...now, key].slice(-keep))); }}>치우기</button>}
                </div>
                {w.approvals.map((a) => <CardView key={a.id} room={w.id} card={{ id: a.id, approval: a }} onClose={reload} />)}
                {w.questions.map((q) => <CardView key={q.id} room={w.id} card={{ id: q.id, question: q }} onClose={reload} />)}
                {w.stopped && <Stopped key={w.stopped.key} room={w.id} title={w.title} stopped={w.stopped} onSent={reload} />}
              </li>
            ))}</ul>
          )}
        </section>
      )}
    </>
  );
}

/** 멈춘 작업방의 마지막 답과 답장 칸 — 보내면 그 방에 직접 쓴 말이 된다. */
function Stopped({ room, title, stopped, onSent }: { room: string; title: string; stopped: NonNullable<SubWaitJson["stopped"]>; onSent: () => void }) {
  const [text, setText] = useDraft(stopped.key, "reply", () => "");
  const [sent, setSent] = useState(false); // 그 방이 답하기 시작하면 목록에서 빠진다
  const act = useAction(room);
  const shut = act.busy || sent || !text.trim();
  const send = async () => {
    if (shut || !(await act.run("Send", { text }))) return;
    setSent(true);
    setText("");
    onSent();
  };
  const touch = useMedia("(pointer: coarse)"); // 본 입력칸과 같게 — 폰에서 Enter는 줄바꿈
  const enter = (e: KeyboardEvent) => {
    if (e.key !== "Enter" || e.shiftKey || e.nativeEvent.isComposing || touch) return;
    e.preventDefault();
    void send();
  };
  return (
    <>
      {stopped.failed ? <div className="error-line">마지막 실행 실패: {stopped.text}</div>
        : stopped.text ? <div className="plan-text" tabIndex={0}>{stopped.text}</div> : <div className="muted">답 글 없이 끝났어요.</div>}
      <div className="sub-waits-reply">
        <textarea className="field" rows={1} placeholder="이 작업방에 답장" aria-label={`${title} 방에 답장`} value={text} disabled={act.busy || sent} onChange={(e) => setText(e.target.value)} onKeyDown={enter} />
        <button type="button" className="btn primary" disabled={shut} onClick={() => void send()}>{sent ? "보냄" : "보내기"}</button>
      </div>
      <ErrorLine text={act.error} />
    </>
  );
}
