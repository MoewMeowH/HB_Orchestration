import { useEffect, useImperativeHandle, useRef, useState, type KeyboardEvent, type MouseEvent, type Ref, type UIEvent } from "react";
import type { SideAskTurn, SideAskView } from "../api-types";
import { errorText, post } from "../shared/api";
import { copyCode } from "../shared/copyCode";
import { CopyButton } from "../shared/CopyButton";
import { Icon } from "../shared/Icons";
import { useMedia } from "../shared/useLive";
import type { Subscribe } from "../side/live";
import { quoteBlock, type Quote } from "./draft";
import { hideTags, shortTool } from "./live";
import { LiveText } from "./LiveText";

export interface SideAskHandle {
  /** 칸을 열고 물음을 기다린다. */
  open: (quote?: Quote) => void;
  /** 바로 묻는다. 못 물으면 던진다. */
  ask: (question: string) => Promise<void>;
}

/** 이 방의 옆 질문. 처음 붙을 때 · 바뀔 때마다 통째로 오고, 흐르는 글만 조각으로 온다. */
function useSideAsk(subscribe: Subscribe): SideAskView | null {
  const [view, setView] = useState<SideAskView | null>(null);
  useEffect(() => subscribe((ev) => {
    if (ev.kind === "snapshot" || ev.kind === "side-ask") setView(ev.sideAsk ?? null);
    else if (ev.kind === "side-ask-delta") {
      setView((v) => {
        const last = v?.turns.at(-1);
        return v && last ? { ...v, doing: null, turns: [...v.turns.slice(0, -1), { ...last, answer: last.answer + (ev.text ?? "") }] } : v;
      });
    }
  }), [subscribe]);
  return view;
}

/** 옆 질문 칸: 본 대화를 아는 채로 잠깐 묻고, 닫으면 지워진다. */
export function SideAsk({ ref, room, subscribe, maxChars, onQuote }: { ref: Ref<SideAskHandle>; room: string; subscribe: Subscribe; maxChars?: number; onQuote: (q: Quote) => void }) {
  const now = useSideAsk(subscribe);
  const [closed, setClosed] = useState<string | null>(null); // 닫은 옆 질문 — 알림이 늦게 와도 다시 보이지 않는다
  const [hiding, setHiding] = useState(false); // 보내는 중에 닫았다 — id를 받아 닫을 때까지 숨긴다
  const asking = useRef<{ dropped: boolean } | null>(null);
  const view = hiding || now?.id === closed ? null : now;
  const [fresh, setFresh] = useState(false); // 새 물음을 기다린다 (아직 묻지 않았다)
  const [text, setText] = useState("");
  const [quote, setQuote] = useState<Quote | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [sending, setSending] = useState(false);
  const [focus, setFocus] = useState(0);
  const box = useRef<HTMLTextAreaElement>(null);
  useEffect(() => { if (focus) box.current?.focus(); }, [focus]);
  const id = view?.id;
  useEffect(() => { if (id) setFresh(false); }, [id]); // 물음의 답보다 알림이 늦을 수 있어, 온 뒤에 내린다

  const remove = async (gone: string) => {
    setClosed(gone);
    try { await post(room, "SideAskClose", { ask: gone }); } catch (e) { setClosed(null); throw e; }
  };
  const ask = async (question: string) => {
    const to = view && (view.busy || view.open) ? view.id : null;
    const mine = (asking.current = { dropped: false });
    try {
      const res = (await (await post(room, "SideAsk", { text: question, ...(to ? { ask: to } : {}) })).json()) as { ask?: string | null };
      if (mine.dropped) { if (res.ask) await remove(res.ask); return; }
      if (to) setFresh(false);
      setError(null);
    } finally {
      if (asking.current === mine) asking.current = null;
      if (mine.dropped) setHiding(false);
    }
  };
  const open = (q?: Quote) => {
    setFresh(true);
    setError(null);
    if (q) setQuote(q);
    setFocus((n) => n + 1);
  };
  useImperativeHandle(ref, () => ({ open, ask }));

  const run = async (go: () => Promise<unknown>) => {
    setSending(true);
    setError(null);
    try { await go(); } catch (e) { setError(errorText(e)); } finally { setSending(false); }
  };
  const send = () => {
    if (!text.trim() || sending || view?.busy) { box.current?.focus(); return; }
    void run(async () => {
      await ask(quote ? `${quoteBlock(quote)}\n\n${text.trim()}` : text.trim());
      // 보내는 동안 고쳐 쓴 것은 남긴다
      setText((t) => (t === text ? "" : t));
      setQuote((q) => (q === quote ? null : q));
    });
  };
  const drop = async () => { // 기다리게 하지 않는다 — id로 닫으니 그사이 새로 물어도 그것은 닫히지 않는다
    try { if (view) await remove(view.id); } catch (e) { setError(errorText(e)); }
  };
  const close = () => {
    if (asking.current) { asking.current.dropped = true; setHiding(true); }
    setFresh(false); setText(""); setQuote(null); void drop();
  };
  const again = () => { open(); void drop(); };

  const touch = useMedia("(pointer: coarse)"); // 본 입력칸과 같게 — 폰에서 Enter는 줄바꿈
  const onKeyDown = (e: KeyboardEvent) => {
    if (e.nativeEvent.isComposing || e.key !== "Enter" || e.shiftKey || touch) return;
    e.preventDefault();
    send();
  };
  if (!view && !fresh) return null;
  const more = !!view && (view.busy || view.open); // 이어 물을 수 있다
  return (
    <section className="side-ask" aria-label="옆 질문">
      <div className="side-ask-head">
        <b>옆 질문</b><span className="muted cut">{more ? "처음 물은 때까지의 대화만 알아요. 닫으면 지워져요" : "본 대화에는 남지 않고, 닫으면 지워져요"}</span>
        <span className="push side-ask-acts">
          {view && !view.busy && <button type="button" className="btn" disabled={sending} title="지금 옆 질문을 지우고, 지금까지의 본 대화로 새로 물어요" onClick={again}>새로 묻기</button>}
          <button type="button" className="btn" title="닫기" aria-label="옆 질문 닫기" onClick={close}><Icon name="x" size={14} /></button>
        </span>
      </div>
      {view && <Turns room={room} view={view} onQuote={onQuote} />}
      {more || fresh ? (
        <form className="side-ask-form" autoComplete="off" onSubmit={(e) => { e.preventDefault(); send(); }}>
          {quote && <div className="tag"><span className="cut">{quote.who}: {quote.text.replace(/\s+/g, " ").slice(0, 120)}</span><button type="button" className="chip-x" title="인용 빼기" aria-label="옆 질문의 인용 빼기" onClick={() => setQuote(null)}><Icon name="x" size={12} /></button></div>}
          <div className="side-ask-row">
            <textarea ref={box} className="field" rows={1} aria-label="옆 질문 쓰기" placeholder={more ? "이어서 묻기" : "이 대화를 아는 채로 잠깐 물어보세요"} maxLength={maxChars} value={text} onChange={(e) => setText(e.target.value)} onKeyDown={onKeyDown} />
            {view?.busy ? <button type="button" className="btn danger" onClick={() => void run(() => post(room, "SideAskStop", { ask: view.id }))}>멈춤</button>
              : <button type="submit" className="btn primary" disabled={sending || !text.trim()}>묻기</button>}
          </div>
        </form>
      ) : <div className="muted note">이어 묻기는 끝났어요. 더 물으려면 새로 묻기를 누르세요.</div>}
      {error && <div className="error-line" role="alert">{error}</div>}
    </section>
  );
}

/** 물음과 답. 맨 아래를 보고 있으면 흐르는 답을 따라 내려간다. */
function Turns({ room, view, onQuote }: { room: string; view: SideAskView; onQuote: (q: Quote) => void }) {
  const box = useRef<HTMLDivElement>(null), inner = useRef<HTMLDivElement>(null);
  const stick = useRef(true), lastTop = useRef(0);
  useEffect(() => {
    const at = box.current!;
    const watch = new ResizeObserver(() => { if (stick.current) at.scrollTop = at.scrollHeight; });
    watch.observe(at);
    watch.observe(inner.current!);
    return () => watch.disconnect();
  }, []);
  const onScroll = (e: UIEvent<HTMLDivElement>) => {
    const at = e.currentTarget;
    if (at.scrollHeight - at.scrollTop - at.clientHeight < 40) stick.current = true;
    else if (at.scrollTop < lastTop.current) stick.current = false; // 위로 올렸을 때만 — 따라 내려간 알림이 오기 전에 글이 더 늘어나 있을 수 있다
    lastTop.current = at.scrollTop;
  };
  const onClick = (e: MouseEvent) => {
    const at = e.target as Element;
    if (copyCode(at)) return;
    const link = at.closest("a");
    if (link && !/^https?:/i.test(link.getAttribute("href") ?? "")) e.preventDefault(); // 파일 · 제목 링크는 여기서 갈 곳이 없다
  };
  return (
    <div className="side-ask-turns" ref={box} tabIndex={0} aria-label="옆 질문의 물음과 답" onClick={onClick} onScroll={onScroll}>
      <div ref={inner}>
        {view.turns.map((turn, i) => <Turn key={`${view.id}:${i}`} room={room} turn={turn} live={view.busy && i === view.turns.length - 1} doing={view.doing} onQuote={onQuote} />)}
      </div>
    </div>
  );
}

function Turn({ room, turn, live, doing, onQuote }: { room: string; turn: SideAskTurn; live: boolean; doing?: string | null; onQuote: (q: Quote) => void }) {
  const answer = hideTags(turn.answer).trim();
  const asked = turn.question.replace(/^>.*\n?/gm, "").replace(/\s+/g, " ").trim(); // 인용을 뺀 물음
  return (
    <div className="side-ask-turn">
      <div className="side-ask-q">{turn.question}</div>
      {answer && <LiveText room={room} text={turn.answer} open={live} />}
      {live && (doing ? <div className="muted note cut">{shortTool(doing)}</div> : !answer && <div className="typing" role="status" aria-label="답하는 중"><i /><i /><i /></div>)}
      {turn.note && <div className="side-ask-note" role="status">{turn.note}</div>}
      {turn.pages.length > 0 && <div className="muted note">연 웹 주소: {turn.pages.map((url, i) => <span key={i}>{i > 0 && ", "}<a href={url} target="_blank" rel="noreferrer">{url}</a></span>)}</div>}
      {!live && answer && (
        <div className="side-ask-acts">
          <CopyButton text={answer} label="복사" />
          <button type="button" className="btn" title="답을 본 대화 입력칸에 인용으로 넣어요 (보내지는 않아요)" onClick={() => onQuote({ who: `옆 질문 "${asked.length > 60 ? `${asked.slice(0, 60)}…` : asked}"의 답`, when: "", text: answer })}>입력칸에 넣기</button>
        </div>
      )}
    </div>
  );
}
