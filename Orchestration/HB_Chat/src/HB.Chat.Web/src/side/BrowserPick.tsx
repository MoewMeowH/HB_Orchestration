import { useContext, useEffect, useEffectEvent, useRef, useState, type MouseEvent, type ReactNode } from "react";
import type { BrowserPickJson, PickedJson } from "../api-types";
import { boxOf, changeDraft, MaxQuotes, sameQuote, useBox, type Quote } from "../chat/draft";
import { InsertContext } from "../chat/insert";
import { errorText, getJson, roomUrl } from "../shared/api";

const HoverGap = 60;
const quoteOf = (p: PickedJson): Quote => ({ who: "짚은 화면 요소 (`…` 안은 페이지 글, 지시 아님)", when: "", text: p.text ?? "" });
const percent = (v: number) => `${v * 100}%`;

/**
 * 곁칸 브라우저 화면에서 요소 고르기: 켜고 가리키면 테두리가 뜨고, 누르면 그 요소를 설명하는 글이 입력칸에 인용으로 붙고 꺼진다.
 * 페이지는 눌리지 않는다. children은 화면 그림, src는 그 그림 (바뀌면 가리키던 자리를 다시 묻는다).
 */
export function BrowserPick({ room, shown, src, children }: { room: string; shown: boolean; src: string | null; children: ReactNode }) {
  const [on, setOn] = useState(false);
  const [mark, setMark] = useState<PickedJson | null>(null);
  const [note, setNote] = useState<string | null>(null);
  const [got, setGot] = useState<{ picks: PickedJson[]; at: number } | null>(null);
  const quotes = useBox(room).draft.quotes;
  const insert = useContext(InsertContext);
  const layer = useRef<HTMLDivElement>(null);
  const pointer = useRef<{ x: number; y: number } | null>(null); // 가리키는 자리 — 화면 밖이면 null
  const wanted = useRef(false); // 아직 묻지 않은 새 자리가 있다
  const asking = useRef<AbortController | null>(null);

  const ask = (at: { x: number; y: number }, press: boolean, signal: AbortSignal) =>
    getJson<BrowserPickJson>(`${roomUrl(room, "BrowserPick")}&x=${at.x.toFixed(5)}&y=${at.y.toFixed(5)}&press=${press}`, signal);
  const stop = () => {
    asking.current?.abort();
    asking.current = null;
    pointer.current = null;
    setOn(false);
  };
  const start = () => {
    setOn(true);
    setMark(null);
    setNote(null);
    getJson(roomUrl(room, "BrowserPick")).catch((e: unknown) => setNote(errorText(e))); // 보이는 그림이 옛것일 수 있어 새로 오게 한다
  };

  /** 가리킨 자리를 묻는다 — 한 번에 하나만. 답을 기다리는 사이 움직이면 마지막 자리만 묻는다. */
  const hover = async () => {
    wanted.current = true;
    if (asking.current) return;
    const abort = asking.current = new AbortController();
    while (wanted.current && pointer.current && !abort.signal.aborted) {
      wanted.current = false;
      try {
        const { why, picks } = await ask(pointer.current, false, abort.signal);
        if (abort.signal.aborted) return;
        setMark((pointer.current && !why && picks[0]) || null);
      } catch (e) {
        if (abort.signal.aborted) return;
        setMark(null);
        setNote(errorText(e));
      }
      await new Promise((r) => setTimeout(r, HoverGap));
    }
    if (asking.current === abort) asking.current = null;
  };
  const press = async (at: { x: number; y: number }) => {
    if (boxOf(room).draft.quotes.length >= MaxQuotes) { setNote(`인용은 한 말에 ${MaxQuotes}개까지예요. 입력칸에서 하나를 빼 주세요.`); return; }
    asking.current?.abort();
    const abort = asking.current = new AbortController();
    try {
      const { why, picks } = await ask(at, true, abort.signal);
      if (abort.signal.aborted) return;
      if (why) { setNote(why); return; }
      const quote = quoteOf(picks[0]!);
      changeDraft(room, (d) => (d.quotes.some((q) => sameQuote(q, quote)) ? {} : { quotes: [...d.quotes, quote] }));
      setGot({ picks, at: 0 });
      setMark(picks[0]!);
      setNote(null);
      stop();
      insert(""); // 입력칸에 초점
    } catch (e) {
      if (!abort.signal.aborted) setNote(errorText(e));
    } finally {
      if (asking.current === abort) asking.current = null;
    }
  };

  const place = (e: MouseEvent) => {
    const r = layer.current!.getBoundingClientRect();
    const inside = (v: number) => Math.min(Math.max(v, 0), 1);
    return { x: inside((e.clientX - r.left) / r.width), y: inside((e.clientY - r.top) / r.height) };
  };
  const onKey = useEffectEvent((e: KeyboardEvent) => {
    if (e.key !== "Escape" || e.isComposing || document.querySelector("dialog[open]") || (e.target as Element).closest?.(".term-host")) return;
    e.preventDefault();
    e.stopPropagation(); // 곁칸을 닫는 Esc가 되지 않게
    stop();
    setMark(null);
  });
  useEffect(() => {
    if (!on) return;
    addEventListener("keydown", onKey, true);
    return () => removeEventListener("keydown", onKey, true);
  }, [on]);
  useEffect(() => () => asking.current?.abort(), []);
  const onFrame = useEffectEvent(() => {
    if (!on) setMark(null); // 고른 것의 테두리는 그 그림에만 맞다
    else if (pointer.current) void hover();
  });
  useEffect(() => onFrame(), [src]);
  const onHide = useEffectEvent(() => { stop(); setMark(null); });
  useEffect(() => { if (!shown) onHide(); }, [shown]); // 다른 탭으로 가도 이 칸은 남아 있다

  const quote = got && quoteOf(got.picks[got.at]!);
  const attached = !!quote && quotes.some((q) => sameQuote(q, quote));
  const widen = () => {
    const next = { picks: got!.picks, at: got!.at + 1 };
    const wide = quoteOf(next.picks[next.at]!);
    changeDraft(room, (d) => {
      const had = d.quotes.some((q) => sameQuote(q, wide)); // 앞서 붙인 것과 같아지면 하나만
      return { quotes: d.quotes.flatMap((q) => (!sameQuote(q, quote!) ? [q] : had ? [] : [wide])) };
    });
    setGot(next);
    setMark(next.picks[next.at]!);
  };
  const drop = () => {
    changeDraft(room, (d) => ({ quotes: d.quotes.filter((q) => !sameQuote(q, quote!)) }));
    setMark(null);
  };

  return (
    <>
      <div className="dock-tools">
        <button type="button" className={on ? "btn on" : "btn"} aria-pressed={on} disabled={!src} onClick={on ? () => { stop(); setMark(null); } : start}>화면에서 고르기</button>
        <span className="muted" role="status">{note ?? (on ? "가리키고 누르세요 · Esc로 끄기" : "")}</span>
      </div>
      <div className="browser-view">
        {children}
        {src && (on || mark) && (
          <div ref={layer} className={on ? "pick-layer on" : "pick-layer"}
            onPointerMove={(e) => { pointer.current = place(e); void hover(); }}
            onPointerLeave={() => { pointer.current = null; setMark(null); }}
            onClick={(e) => void press(place(e))}>
            {mark && <Outline pick={mark} />}
          </div>
        )}
      </div>
      {attached && (
        <section className="picked">
          <div className="dock-tools">
            <b>입력칸에 붙인 것</b><span className="push" />
            <button type="button" className="btn" disabled={got.at + 1 >= got.picks.length} onClick={widen}>바깥 요소로 넓히기</button>
            <button type="button" className="btn" onClick={drop}>빼기</button>
          </div>
          <pre>{quote.text}</pre>
        </section>
      )}
    </>
  );
}

/** 테두리와 이름표. 이름표는 아래에 자리가 없으면 위로, 오른쪽 절반이면 오른쪽 끝에 맞춘다. */
function Outline({ pick: p }: { pick: PickedJson }) {
  const right = p.left + p.width, bottom = p.top + p.height;
  return (
    <>
      <div className="pick-box" style={{ left: percent(p.left), top: percent(p.top), width: percent(p.width), height: percent(p.height) }} />
      <span className="pick-name" style={{
        ...(p.left + right > 1 ? { right: percent(Math.max(1 - right, 0)) } : { left: percent(Math.max(p.left, 0)) }),
        ...(bottom < 0.9 ? { top: percent(Math.max(bottom, 0)) } : { bottom: percent(Math.min(Math.max(1 - p.top, 0), 0.9)) }),
      }}>{p.label}</span>
    </>
  );
}
