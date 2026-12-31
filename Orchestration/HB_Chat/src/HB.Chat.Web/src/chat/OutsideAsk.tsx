import { useEffect, useImperativeHandle, useRef, useState, type KeyboardEvent, type ReactNode, type Ref } from "react";
import type { OutsideChoicesJson, OutsideGeminiJson } from "../api-types";
import { errorText, post } from "../shared/api";
import { Icon } from "../shared/Icons";
import { useMedia } from "../shared/useLive";
import { useRoomJson } from "../shared/useRoomJson";
import { asksCanary, Canary } from "./Canary";
import { sameQuote, type Quote } from "./draft";
import { LiveText } from "./LiveText";

export type OutsideAi = "codex" | "gemini";

export interface OutsideAskHandle {
  /** 칸을 열고 물음을 기다린다. 이미 열려 있으면 고른 말만 더한다. ais를 주면 그 AI만 고른 채로 연다. */
  open: (quote?: Quote, ais?: OutsideAi[]) => void;
}

/** 마지막에 고른 것. 모델 · 강도가 비면 Codex 기본. */
interface Picks { codex: boolean; gemini: boolean; codexModel: string; effort: string; geminiModel: string }
const picksKey = "hbchat.outside";
const firstPicks: Picks = { codex: true, gemini: true, codexModel: "", effort: "", geminiModel: "" };
function readPicks(): Picks {
  try { return { ...firstPicks, ...(JSON.parse(localStorage.getItem(picksKey) ?? "{}") as Partial<Picks>) }; } catch { return firstPicks; }
}

const DefaultEfforts = ["low", "medium", "high", "xhigh", "max"]; // 모델을 고르지 않았을 때 (서버 CodexModels와 같다)
const PreviewChars = 2000;

/** 밖에 묻는 칸: 고른 말과 내 말을 Codex · Gemini에 바로 보낸다. 답은 대화 속 카드로 온다. */
export function OutsideAsk({ ref, room, onSent }: { ref: Ref<OutsideAskHandle>; room: string; onSent: () => void }) {
  const [shown, setShown] = useState(false);
  const [opened, setOpened] = useState(0);
  const [quotes, setQuotes] = useState<Quote[]>([]);
  const [text, setText] = useState("");
  const [saved, setSaved] = useState(readPicks);
  const [once, setOnce] = useState<Partial<Picks>>({}); // 이어 묻기로 고른 AI — 이 물음에만 쓰고 기억하지 않는다
  const picks = { ...saved, ...once };
  const [fresh, setFresh] = useState(false);
  const [sending, setSending] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [canary, setCanary] = useState(false); // 여기서 카나리를 통과했다 — 까닭이 사라져도 통과했다는 글은 남긴다
  const box = useRef<HTMLTextAreaElement>(null);
  const touch = useMedia("(pointer: coarse)"); // 본 입력칸과 같게 — 폰에서 Enter는 줄바꿈
  const { data: choices, error: choicesError, reload: reloadChoices } = useRoomJson<OutsideChoicesJson>(room, "OutsideChoices", shown, opened);
  const { data: gemini, error: geminiError, reload: reloadGemini } = useRoomJson<OutsideGeminiJson>(room, "OutsideGemini", shown && !!choices && !choices.geminiOff, opened); // 처음에는 몇 초 걸린다
  useEffect(() => { if (opened) box.current?.focus(); }, [opened]);

  useImperativeHandle(ref, () => ({
    open: (quote, ais) => {
      setError(null);
      if (quote && !quotes.some((q) => sameQuote(q, quote))) {
        if (choices && quotes.length >= choices.maxQuotes) setError(`옮길 글은 ${choices.maxQuotes}개까지예요.`);
        else setQuotes([...quotes, quote]);
      }
      if (ais) { // 이어 묻기
        setOnce({ codex: ais.includes("codex"), gemini: ais.includes("gemini") });
        setFresh(false);
      }
      setShown(true);
      setOpened((n) => n + 1);
    },
  }));

  const pick = (part: Partial<Picks>) => {
    const next = { ...saved, ...part };
    setSaved(next);
    setOnce((o) => ("codex" in o ? { ...o, ...part } : o));
    localStorage.setItem(picksKey, JSON.stringify(next));
  };

  if (!shown) return null;
  const geminiOff = choices?.geminiOff ?? gemini?.error ?? geminiError;
  const codexOff = choices?.codexOff;
  // 목록에서 사라진 모델 · 강도는 처음 값으로
  const model = choices?.codex.find((m) => m.slug === picks.codexModel);
  const efforts = model ? model.efforts : DefaultEfforts;
  const effort = efforts.includes(picks.effort) ? picks.effort : "";
  const geminiModel = gemini ? (gemini.models.find((m) => m.slug === picks.geminiModel) ?? gemini.models[0])?.slug ?? "" : "";
  const toCodex = picks.codex && !!choices && !codexOff, toGemini = picks.gemini && !!choices && !geminiOff;
  const ais: OutsideAi[] = [...(toCodex ? ["codex" as const] : []), ...(toGemini ? ["gemini" as const] : [])];
  const going = ais.some((ai) => choices?.going.includes(ai));
  const ready = ais.length > 0 && !(toGemini && !geminiModel);

  const close = () => { setShown(false); setQuotes([]); setText(""); setFresh(false); setError(null); setOnce({}); };
  const send = async () => {
    if (sending || !ready || (!text.trim() && quotes.length === 0)) { box.current?.focus(); return; }
    setSending(true);
    setError(null);
    try {
      await post(room, "OutsideAsk", {
        question: text.trim(), quotes: JSON.stringify(quotes), ai: ais,
        ...(toCodex ? { codex: model?.slug ?? "", ...(effort ? { effort } : {}) } : {}),
        ...(toGemini ? { gemini: geminiModel } : {}),
        fresh: String(fresh && going),
      });
      close();
      onSent();
    } catch (e) { setError(errorText(e)); } finally { setSending(false); }
  };
  const onKeyDown = (e: KeyboardEvent) => {
    if (e.nativeEvent.isComposing || e.key !== "Enter" || e.shiftKey || touch) return;
    e.preventDefault();
    void send();
  };
  return (
    <form className="outside-ask" aria-label="밖에 물어보기" autoComplete="off" onSubmit={(e) => { e.preventDefault(); void send(); }}>
      <div className="outside-ask-head">
        <span><b>밖에 물어보기</b> <span className="muted">고른 말과 내 말이 OpenAI · Google로 나가요. 다른 대화는 보내지 않아요.</span></span>
        <button type="button" className="btn push" onClick={close}>닫기</button>
      </div>
      {quotes.length > 0 && (
        <div className="outside-ask-quotes">
          {quotes.map((q, i) => (
            <QuoteLine key={i} who={q.who} when={q.when} onRemove={() => setQuotes(quotes.filter((o) => o !== q))}>
              <LiveText room={room} text={q.text.slice(0, PreviewChars)} open={false} />
              {q.text.length > PreviewChars && <span className="muted">… 모두 {q.text.length.toLocaleString()}자를 보내요</span>}
            </QuoteLine>
          ))}
        </div>
      )}
      <textarea ref={box} className="field" rows={1} aria-label="밖에 물을 말" placeholder={quotes.length > 0 ? "고른 말에 대해 물어보세요" : "Codex · Gemini에 물어보세요"} value={text} onChange={(e) => setText(e.target.value)} onKeyDown={onKeyDown} />
      <div className="outside-ask-row">
        <div className="outside-ask-ai">
          <label><input type="checkbox" checked={toCodex} disabled={!choices || !!codexOff} onChange={(e) => pick({ codex: e.target.checked })} /> Codex</label>
          <select className="field" aria-label="Codex 모델" disabled={!toCodex} value={model?.slug ?? ""} onChange={(e) => pick({ codexModel: e.target.value })}>
            <option value="">Codex 기본</option>
            {choices?.codex.map((m) => <option key={m.slug} value={m.slug}>{m.name}</option>)}
          </select>
          {efforts.length > 0 && (
            <select className="field" aria-label="Codex 강도" disabled={!toCodex} value={effort} onChange={(e) => pick({ effort: e.target.value })}>
              <option value="">기본 강도</option>
              {efforts.map((name) => <option key={name}>{name}</option>)}
            </select>
          )}
        </div>
        <div className="outside-ask-ai">
          <label><input type="checkbox" checked={toGemini} disabled={!choices || !!geminiOff} onChange={(e) => pick({ gemini: e.target.checked })} /> Gemini</label>
          <select className="field" aria-label="Gemini 모델" disabled={!toGemini || !gemini} value={geminiModel} onChange={(e) => pick({ geminiModel: e.target.value })}>
            {gemini ? gemini.models.map((m) => <option key={m.slug} value={m.slug}>{m.name}</option>) : <option value="">{geminiOff ? "쓸 수 없음" : "모델 받는 중…"}</option>}
          </select>
        </div>
        <span className="push outside-ask-acts">
          <button type="button" className={fresh && going ? "btn on" : "btn"} aria-pressed={fresh && going} disabled={!going} title={going ? "누르면 앞에 나눈 대화를 잇지 않고 새로 시작해요" : "이어 갈 대화가 없어 새로 시작해요"} onClick={() => setFresh(!fresh)}>새 대화로</button>
          <button type="submit" className="btn primary" disabled={sending || !ready || (!text.trim() && quotes.length === 0)}>물어보기</button>
        </span>
      </div>
      {choices?.reads && <div className="muted note">Codex · Gemini가 이 방 작업 폴더의 파일을 읽을 수 있고, 읽은 내용도 나가요.</div>}
      {codexOff && <div className="muted note">Codex에는 지금 물을 수 없어요: {codexOff}</div>}
      {toCodex && choices.codexPersonal && <div className="muted note">Codex에는 이 PC의 Codex에 적어 둔 개인 지침도 같이 나가요.</div>}
      {geminiOff && <div className="muted note">Gemini에는 지금 물을 수 없어요: {geminiOff}</div>}
      {(asksCanary(geminiOff) || canary) && <Canary room={room} onPassed={() => { setCanary(true); reloadChoices(); reloadGemini(); }} />}
      {(error ?? choicesError) && <div className="error-line" role="alert">{error ?? choicesError}</div>}
    </form>
  );
}

/** 옮긴 글 한 줄. */
export const QuoteLine = ({ who, when, onRemove, children }: { who: string; when: string; onRemove?: () => void; children: ReactNode }) => (
  <div className="outside-quote">
    <div className="outside-quote-text"><span>{who}{when && ` ${when}`}: </span>{children}</div>
    {onRemove && <button type="button" className="chip-x" title="고른 말 빼기" aria-label="고른 말 빼기" onClick={onRemove}><Icon name="x" size={12} /></button>}
  </div>
);
