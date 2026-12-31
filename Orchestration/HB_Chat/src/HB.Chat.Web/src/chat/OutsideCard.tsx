import { createContext, use, useState } from "react";
import type { MessageJson, OutsideAnswerJson, OutsideAskJson } from "../api-types";
import { errorText, post } from "../shared/api";
import { minSec, shortTime } from "../shared/format";
import { useAction } from "../shared/useAction";
import { useNow } from "../shared/useNow";
import { Html } from "./Body";
import { asksCanary, Canary } from "./Canary";
import { boxOf, changeDraft, useBox, type Attached } from "./draft";
import { askKey } from "./live";
import { LiveText } from "./LiveText";
import { Avatar, CopyRaw } from "./Messages";
import { QuoteLine } from "./OutsideAsk";

interface Asks {
  /** 알림으로 받은 새것 (ChatState.asks). */
  asks: Record<string, OutsideAskJson>;
  /** AI마다 이어 물을 대화 — 이 방의 가장 최근 답의 것. */
  threads: Map<string, string | null | undefined>;
  canAsk: boolean;
  /** 0이면 붙일 수 없는 방. */
  maxAttached: number;
  onAttached: () => void;
}
export const AsksContext = createContext<Asks>({ asks: {}, threads: new Map(), canAsk: false, maxAttached: 0, onAttached: () => {} });

/** 받아 둔 물음 모두, 물은 차례로. */
export const allAsks = (items: MessageJson[], live: Record<string, OutsideAskJson>): OutsideAskJson[] =>
  Object.values({ ...Object.fromEntries(items.flatMap((m) => (m.ask ? [[m.ask.id, m.ask]] : []))), ...live }).sort((a, b) => Date.parse(a.at) - Date.parse(b.at));
export const lastThreads = (asks: OutsideAskJson[]) => new Map(asks.flatMap((ask) => ask.answers.map((a) => [a.ai, a.thread])));

const FoldChars = 1500; // 외부 응답을 접는 길이와 같다
const flowed = new Set<string>(); // 이 화면에서 쓰는 것을 본 답 — 읽던 글이 끝나자마자 접히지 않게

/** 밖에 물은 것 하나와 그 답들. 지휘자는 사용자가 같이 보기로 보내기 전에는 이 글을 모른다. */
export function OutsideCard({ room, ask: recorded }: { room: string; ask: OutsideAskJson }) {
  const { asks, threads, canAsk, maxAttached } = use(AsksContext);
  const ask = asks[recorded.id] ?? recorded;
  const follows = (a: OutsideAnswerJson) => canAsk && a.state !== "busy" && !!a.thread && threads.get(a.ai) === a.thread;
  return (
    <section className="outside-card" aria-label="밖에 물은 것" data-key={askKey(ask.id)}>
      <div className="who"><b>밖에 물어봄</b><span className="when">{shortTime(ask.at)}</span></div>
      {ask.quotes.map((q, i) => <QuoteLine key={i} who={q.who} when={q.when}><Html className="body" html={q.html} /></QuoteLine>)}
      {ask.question && <Html className="body outside-q" html={ask.html} />}
      {ask.answers.map((a) => <Answer key={a.ai} room={room} ask={ask.id} a={a} follows={follows(a)} canAsk={canAsk} />)}
      {(maxAttached > 0 || canAsk) && <Acts room={room} ask={ask} both={ask.answers.length > 1 && ask.answers.every(follows)} />}
    </section>
  );
}

function Answer({ room, ask, a, follows, canAsk }: { room: string; ask: string; a: OutsideAnswerJson; follows: boolean; canAsk: boolean }) {
  const { busy: sending, error, run } = useAction(room);
  const busy = a.state === "busy", id = `${ask}:${a.ai}`;
  if (busy) flowed.add(id);
  const act = (handler: string) => void run(handler, { ask, ai: a.ai });
  return (
    <div className="msg outside-answer" data-ask={ask} data-ai={a.ai} data-state={a.state}>
      <div className="who">
        <Avatar who={{ name: a.name, letter: a.ai === "codex" ? "X" : "G" }} />
        <b>{a.name}</b>
        <span className="detail">{[a.modelName, a.effort].filter(Boolean).join(" · ")}{busy ? <Elapsed since={a.startedAt} /> : a.seconds != null && ` · ${spent(a.seconds)}`}</span>
        <span className="push outside-answer-acts">
          {busy && <button type="button" className="link" disabled={sending} onClick={() => act("OutsideAskStop")}>멈춤</button>}
          {!busy && a.state !== "done" && canAsk && <button type="button" className="link" disabled={sending} title="같은 말을 다시 물어요" onClick={() => act("OutsideAskAgain")}>다시 묻기</button>}
          {follows && <button type="button" className="link" data-ais={a.ai} title={`${a.name}와 나눈 대화를 이어서 물어요`}>이어 묻기</button>}
          {a.text.trim() && <CopyRaw raw={a.text} />}
        </span>
      </div>
      {busy ? a.text && <LiveText room={room} text={a.text} open />
        : a.html && (a.text.length > FoldChars
          ? <details className="long" open={flowed.has(id)}><summary>답 펼치기 ({a.text.length.toLocaleString()}자)</summary><Html className="body" html={a.html} /></details>
          : <Html className="body" html={a.html} />)}
      {busy && (a.doing ? <div className="muted note">{a.doing}</div> : <span className="typing" role="img" aria-label={`${a.name}가 쓰는 중`}><i /><i /><i /></span>)}
      {a.note && <div className="outside-note" role="status">{a.note}</div>}
      {!busy && canAsk && asksCanary(a.note) && <Canary room={room} />}
      {error && <div className="error-line" role="alert">{error}</div>}
    </div>
  );
}

const spent = (seconds: number) => (seconds < 60 ? `${Math.round(seconds)}초` : minSec(Math.round(seconds)));
const Elapsed = ({ since }: { since: string }) => ` · ${spent(Math.max(0, Math.floor((useNow() - Date.parse(since)) / 1000)))}`;

/** 카드 맨 아래. 같이 보기는 입력칸에 붙이기만 한다 — 보내는 것은 사용자가. */
function Acts({ room, ask, both }: { room: string; ask: OutsideAskJson; both: boolean }) {
  const { maxAttached, onAttached } = use(AsksContext);
  const { draft } = useBox(room);
  const [made, setMade] = useState<string | null>(null); // 붙인 파일
  const [sending, setSending] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const attached = made !== null && draft.attached.some((a) => a.path === made);
  const writing = ask.answers.some((a) => a.state === "busy");
  const share = async () => {
    const now = boxOf(room);
    if (now.draft.attached.length + now.uploading >= maxAttached) { setError(`첨부는 한 말에 ${maxAttached}개까지예요.`); return; }
    setSending(true);
    setError(null);
    try {
      const { name, path, url, image } = (await (await post(room, "OutsideAskShare", { ask: ask.id })).json()) as Attached;
      changeDraft(room, (d) => ({ attached: [...d.attached, { name, path, url, image }] }));
      setMade(path);
      onAttached();
    } catch (e) { setError(errorText(e)); } finally { setSending(false); }
  };
  return (
    <div className="outside-card-acts">
      {maxAttached > 0 && ask.answers.some((a) => a.text.trim()) && (
        <button type="button" className="btn primary" disabled={sending || writing || attached} title={writing ? "답이 끝난 뒤 누를 수 있어요" : "물음과 답을 파일로 입력칸에 붙여요 (보내지는 않아요)"} onClick={() => void share()}>지휘자와 같이 보기</button>
      )}
      {both && <button type="button" className="btn" data-ais={ask.answers.map((a) => a.ai).join(" ")}>둘에게 이어 묻기</button>}
      <span className="muted">{attached ? "입력칸에 붙였어요. 보내면 지휘자가 읽어요" : "누르기 전에는 지휘자가 읽지 않아요"}</span>
      {error && <div className="error-line" role="alert">{error}</div>}
    </div>
  );
}
