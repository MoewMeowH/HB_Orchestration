import { useEffect, useImperativeHandle, useRef, useState, type ClipboardEvent, type KeyboardEvent, type ReactNode, type Ref } from "react";
import type { ChatJson, QueuedMessage, StepItem } from "../api-types";
import { errorText, post, type Fields } from "../shared/api";
import { Icon } from "../shared/Icons";
import { Menu } from "../shared/Menu";
import { mini, phone } from "../shared/nav";
import { useAction } from "../shared/useAction";
import { useMedia } from "../shared/useLive";
import { useRoomJson } from "../shared/useRoomJson";
import type { AskRest } from "../side/live";
import { boxOf, changeDraft, countUpload, MaxQuotes, quoteBlock, rememberSent, sameQuote, useBox, type Attached, type Draft, type Quote } from "./draft";
import { displayText, type WaitingMessage } from "./live";
import { ModePick } from "./ModePick";
import { tableText } from "./pasteTable";

export interface ComposerHandle {
  quote: (q: Quote) => void;
  /** 글을 입력칸 끝에 넣는다 (보내지 않는다). */
  insert: (text: string) => void;
  /** 쓰던 것은 두고 이 말만 바로 보낸다. 보냈으면 true. */
  say: (text: string) => Promise<boolean>;
  focus: () => void;
  upload: (files: File[]) => void;
}

interface Props {
  ref: Ref<ComposerHandle>; room: string; chat: ChatJson | null; busy: boolean; queue: WaitingMessage[]; unsent: QueuedMessage[]; steps: StepItem[]; peers: string[]; refresh: number;
  /** 옆 질문을 한다. 물음이 비면 칸만 연다. */
  onSideAsk: (question: string) => Promise<void>;
  /** 밖에 묻는 칸을 연다. */
  onOutsideAsk: () => void;
  askRest: AskRest; onPatch: (saved: Partial<ChatJson>) => void; onSettings: () => void; onSwitched: () => void; onPick: (id: string) => void; onSent: () => void; onAttached: () => void;
}

/** 방마다 마지막으로 보낸 요청. 요청이 겹치면 나중 말이 먼저 닿기도 해서, 앞 요청이 끝난 뒤(실패했어도) 다음을 보낸다. */
const lastSent = new Map<string, Promise<unknown>>();
function postInOrder(room: string, handler: string, fields: Fields) {
  const go = () => post(room, handler, fields);
  const sent = (lastSent.get(room) ?? Promise.resolve()).then(go, go);
  lastSent.set(room, sent);
  return sent;
}

export function Composer({ ref, room, chat, busy, queue, unsent, steps, peers, refresh, askRest, onPatch, onSettings, onSwitched, onPick, onSent, onAttached, onSideAsk, onOutsideAsk }: Props) {
  const { draft, uploading } = useBox(room);
  const [error, setError] = useState<string | null>(null);
  const [picking, setPicking] = useState(false);
  const alive = useRef(true);
  const box = useRef<HTMLTextAreaElement>(null);
  const fileInput = useRef<HTMLInputElement>(null);
  useEffect(() => { alive.current = true; return () => { alive.current = false; }; }, []);

  const change = (f: (d: Draft) => Partial<Draft>) => changeDraft(room, f);
  const focusEnd = () => requestAnimationFrame(() => { // 글이 그려진 뒤
    const at = box.current;
    at?.focus();
    at?.setSelectionRange(at.value.length, at.value.length);
  });

  const canAttach = !!chat && chat.trashDays == null;
  const canRequest = !!chat?.canModeRequest && !phone;
  const canSideAsk = canAttach && !chat.codex && !phone;
  const canOutside = !!chat?.canAskOutside;
  const upload = async (files: File[]) => {
    setError(null);
    if (!chat) { if (files.length) setError("방 정보를 아직 받지 못해 첨부할 수 없어요. 잠시 뒤 다시 넣으세요."); return; }
    if (!canAttach) { if (files.length) setError("휴지통에 있는 방이에요. 되살린 뒤 첨부하세요."); return; }
    for (const f of files) {
      const now = boxOf(room);
      if (now.draft.attached.length + now.uploading >= chat.maxAttachments) { setError(`첨부는 한 말에 ${chat.maxAttachments}개까지예요.`); return; }
      if (f.size > chat.maxAttachmentBytes) { setError(`${f.name}: 파일 하나는 ${Math.round(chat.maxAttachmentBytes / 1048576)}MB까지예요.`); continue; }
      countUpload(room, 1);
      try {
        const res = await post(room, "Attach", { file: f.name ? f : new File([f], "capture.png", { type: f.type }) });
        const { name, path, url, image } = (await res.json()) as Attached;
        change((d) => ({ attached: [...d.attached, { name, path, url, image }] }));
        onAttached();
      } catch (e) {
        setError(`${f.name}: ${errorText(e)}`);
      } finally {
        countUpload(room, -1);
      }
    }
  };

  useImperativeHandle(ref, () => ({
    quote: (q) => {
      const { quotes } = boxOf(room).draft;
      const again = quotes.some((o) => sameQuote(o, q));
      const full = !again && quotes.length >= MaxQuotes;
      setError(full ? `인용은 한 말에 ${MaxQuotes}개까지예요.` : null);
      if (!again && !full) change((d) => ({ quotes: [...d.quotes, q] }));
      box.current?.focus();
    },
    insert: (text) => { change((d) => ({ text: [d.text.trimEnd(), text].filter(Boolean).join("\n\n") })); focusEnd(); },
    say: async (text) => {
      setError(null);
      try { await postInOrder(room, "Send", { text }); } catch (e) { setError(errorText(e)); return false; }
      onSent();
      return true;
    },
    focus: () => focusEnd(),
    upload: (files) => void upload(files),
  }));

  /** 답하는 중이면 Send는 기다렸다가, Interrupt는 답을 멈추고, Steer는 멈추지 않고 넣는다. */
  const send = async (how: "Send" | "Interrupt" | "Steer") => {
    const { draft: d, uploading: left } = boxOf(room);
    const text = d.text.trim();
    if (!text && d.attached.length === 0) { box.current?.focus(); return; }
    if (left > 0) { setError("첨부를 올리는 중이에요. 다 올라간 뒤 보내세요."); return; } // 지금 보내면 그 파일이 다음 말로 넘어간다
    if (d.quotes.length > MaxQuotes) { setError(`인용은 한 말에 ${MaxQuotes}개까지예요. 빼고 다시 보내세요.`); return; } // 보내지 못한 말이 새로 단 인용과 합쳐졌다
    setError(null);
    const bare = d.quotes.length === 0 && d.attached.length === 0;
    const bang = bare && !d.request ? /^!\s*(\S[\s\S]*)$/.exec(text)?.[1] : undefined;
    if (bang && /[\r\n]/.test(bang)) { setError("'!' 명령은 한 줄만 돼요."); return; }
    // 앱이 처리하는 기본 명령 — CLI는 새 세션으로 넘어가거나 이 세션에서만 바꾼다
    const slash = d.request || bang ? null : /^\/(clear|reset|new|model|effort|btw)(?=\s|$)([\s\S]*)$/.exec(text);
    if (slash && !bare) { setError(`/${slash[1]}에는 인용 · 첨부를 붙일 수 없어요. 빼고 다시 보내세요.`); return; }

    // 응답을 기다리는 사이 이어 쓴 글이 앞 글에 붙거나 같은 말이 두 번 가지 않게 먼저 비우고, 실패하면 되돌린다
    change(() => ({ text: "", quotes: [], attached: [], request: null }));
    try {
      if (bang) await postInOrder(room, "Shell", { command: bang.trim() });
      else if (slash && /^(clear|reset|new)$/.test(slash[1]!)) {
        const { id } = (await (await postInOrder(room, "NewSession", {})).json()) as { id: string };
        if (alive.current) onPick(id); // 그 사이 다른 방으로 옮겼으면 그 이동을 덮지 않는다
        return;
      } else if (slash && slash[1] === "btw") {
        await onSideAsk(slash[2]!.trim());
        return;
      } else if (slash) {
        await postInOrder(room, "SlashSetting", { name: slash[1]!, value: slash[2]!.trim() });
        onSettings();
        return;
      } else {
        const said = [...d.quotes.map(quoteBlock), d.text].join("\n\n");
        const files = d.attached.map((a) => `[첨부] ${a.path}`).join("\n");
        const full = files ? (said.trim() ? `${said.trimEnd()}\n\n${files}` : files) : said;
        rememberSent(room, full, d);
        if (d.request) await postInOrder(room, "ModeRequest", { text: full, ...d.request.fields, ...(how === "Interrupt" ? { interrupt: "true" } : {}) });
        else await postInOrder(room, how, { text: full });
      }
      onSent();
    } catch (e) {
      setError(errorText(e));
      change((now) => ({ text: now.text || d.text, quotes: [...d.quotes, ...now.quotes.filter((q) => !d.quotes.some((o) => sameQuote(o, q)))], attached: [...d.attached, ...now.attached], request: now.request ?? d.request }));
    }
  };

  const list = useCommandList(room, refresh, draft.text, (text) => { change(() => ({ text })); focusEnd(); });
  const touch = useMedia("(pointer: coarse)"); // 폰 키보드에는 Shift+Enter가 없다 — Enter는 줄바꿈, 보내기는 단추로
  const onKeyDown = (e: KeyboardEvent) => {
    if (e.nativeEvent.isComposing) return; // 한글 조합 중 Enter는 글자 확정이다
    if (list.onKey(e)) return;
    if (e.key === "Enter" && !e.shiftKey && !touch) { e.preventDefault(); void send("Send"); }
  };
  const onPaste = (e: ClipboardEvent<HTMLTextAreaElement>) => {
    const { files, types } = e.clipboardData;
    const table = tableText(e.clipboardData.getData("text/html"));
    if (table) {
      const { value, selectionStart: from, selectionEnd: to, maxLength } = e.currentTarget;
      const before = value.slice(0, from), after = value.slice(to);
      // 표에 붙은 글은 표의 한 줄로 읽힌다 — 빈 줄로 뗀다
      const text = (!before.trim() || before.endsWith("\n\n") ? "" : before.endsWith("\n") ? "\n" : "\n\n") + table.text + (after.startsWith("\n\n") ? "" : after.startsWith("\n") ? "\n" : "\n\n");
      const why = table.over ? table.over
        : maxLength >= 0 && before.length + text.length + after.length > maxLength ? `표로 바꾸면 ${maxLength.toLocaleString()}자를 넘어` : null;
      setError(why && `${why} 글자로 붙였어요.`);
      if (why) return;
      e.preventDefault();
      document.execCommand("insertText", false, text); // 값을 직접 바꾸면 Ctrl+Z가 글을 망가뜨린다
      return;
    }
    // 글자가 같이 있으면(Word 복사 등) 보통 붙여 넣기
    if (files.length === 0 || types.includes("text/plain") || types.includes("text/html")) return;
    e.preventDefault();
    void upload([...files]);
  };
  const stop = useAction(room);
  const { quotes, attached, request } = draft;
  const canSteer = !chat?.codex;
  const canBreakIn = busy && (!mini || !!draft.text.trim() || attached.length > 0);
  return (
    <div className="composer">
      {!mini && peers.length > 0 && <div className="warn-line" role="status"><Icon name="alert" size={14} /> 같은 저장소에서 {peers.map((n) => `'${n}'`).join(", ")} 작업 중이에요. 커밋 전에 곁칸 '변경 내용'에서 인덱스를 보세요.</div>}
      {unsent.length > 0 && <Unsent room={room} items={unsent} />}
      {queue.length > 0 && <Queue room={room} items={queue} canSteer={canSteer} onError={setError} />}
      {picking && <ModePick room={room} current={request} onClose={() => { setPicking(false); box.current?.focus(); }} onPick={(r) => { change(() => ({ request: r })); setPicking(false); box.current?.focus(); }} />}
      {list.view}
      <form className="island" autoComplete="off" onSubmit={(e) => { e.preventDefault(); void send("Send"); }}>
        {!mini && <StepsTray steps={steps} />}
        {quotes.map((q, i) => <Tag key={i} onRemove={() => change((d) => ({ quotes: d.quotes.filter((o) => o !== q) }))} label="인용 빼기">{q.who}{q.when && ` ${q.when}`}: {q.text.replace(/\s+/g, " ").slice(0, 120)}</Tag>)}
        {request && <Tag onRemove={() => change(() => ({ request: null }))} label="외부 요청 빼기">외부 요청: {request.label} — 이 말과 함께 보내요</Tag>}
        {(attached.length > 0 || uploading > 0) && (
          <div className="attach-chips">
            {attached.map((a) => (
              <span key={a.path} className="chip attach-chip">
                {a.image && <img src={a.url} alt="" />}<span className="cut">{a.name}</span>
                <button type="button" className="chip-x" title="이번 말에서 빼기 (첨부 탭에는 남아요)" aria-label={`${a.name} 첨부 빼기`} onClick={() => change((d) => ({ attached: d.attached.filter((b) => b.path !== a.path) }))}><Icon name="x" size={12} /></button>
              </span>
            ))}
            {uploading > 0 && <span className="muted">올리는 중 {uploading}개…</span>}
          </div>
        )}
        <textarea id="text" ref={box} rows={1} aria-label="지휘자에게 말하기" placeholder={mini || touch ? "지휘자에게 말하기" : "지휘자에게 말하기 (Enter 보내기 · Shift+Enter 줄바꿈)"} maxLength={chat?.maxPromptChars}
          value={draft.text} onChange={(e) => { list.reopen(); change(() => ({ text: e.target.value })); }} onKeyDown={onKeyDown} onPaste={onPaste} onBlur={list.close} {...list.aria} />
        {(error ?? stop.error) && <div className="error-line" role="alert">{error ?? stop.error}</div>}
        <div className="island-bar">
          {(canAttach || canRequest) && (
            <Menu label={<Icon name="plus" />} title={`${phone ? "첨부" : `첨부 · 외부 에이전트 요청${canSideAsk ? " · 옆 질문" : ""}`}${canOutside ? " · 밖에 물어보기" : ""}`} up>
              {canAttach && <button type="button" title={`끌어 놓기 · 캡처 붙여 넣기도 돼요 (하나 ${Math.round(chat.maxAttachmentBytes / 1048576)}MB, ${chat.maxAttachments}개까지)`} onClick={() => fileInput.current?.click()}>파일 첨부</button>}
              {canRequest && <button type="button" title="모드 · 에이전트 · 강도를 골라 외부에 요청하기" onClick={() => setPicking(true)}>외부 에이전트 요청</button>}
              {canSideAsk && <button type="button" title="이 대화를 아는 채로 잠깐 물어요. 본 대화에는 남지 않아요 (/btw 물음)" onClick={() => void onSideAsk("")}>옆 질문</button>}
              {canOutside && <button type="button" title="Codex · Gemini에 바로 물어요. 지휘자는 같이 보기를 누르기 전에는 읽지 않아요" onClick={onOutsideAsk}>밖에 물어보기</button>}
            </Menu>
          )}
          <input ref={fileInput} type="file" multiple hidden onChange={(e) => { void upload([...(e.target.files ?? [])]); e.target.value = ""; }} />
          {chat && !mini && <Switches room={room} chat={chat} askRest={askRest} onPatch={onPatch} onSwitched={onSwitched} onError={setError} />}
          <span className="push island-acts">
            {busy && <button type="button" className="btn danger" disabled={stop.busy} {...named("중지")} onClick={() => void stop.run("Stop")}>{mini ? <Icon name="stop" /> : "중지"}</button>}
            {canBreakIn && <button type="button" className="btn" {...named("멈추고 보내기")} title="멈추고 보내기 — 답을 멈추고 이 말을 바로 보내요 (기다리는 말은 남아요)" onClick={() => void send("Interrupt")}>{mini ? <Icon name="bolt" /> : "멈추고 보내기"}</button>}
            {canBreakIn && canSteer && !request && <button type="button" className="btn" {...named("끼어들기")} title={`끼어들기 — 답을 멈추지 않고 이 말을 넣어요. ${SteerWhen}`} onClick={() => void send("Steer")}>{mini ? <Icon name="chevronRight" /> : "끼어들기"}</button>}
            <button type="submit" className="btn primary" {...named("보내기")}>{mini ? <Icon name="send" /> : "보내기"}</button>
          </span>
        </div>
      </form>
      {chat && !mini && <details className="hint"><summary>권한: {chat.levelName}</summary>{chat.levelText}</details>}
    </div>
  );
}

const SteerWhen = "하던 도구가 끝나면 읽어요. 글만 쓰는 중이면 그 글을 다 쓴 뒤에 읽어요.";

/** 미니 창의 단추는 그림뿐이라 이름을 따로 단다. */
const named = (name: string) => (mini ? { "aria-label": name, title: name } : {});

const Tag = ({ label, onRemove, children }: { label: string; onRemove: () => void; children: ReactNode }) => (
  <div className="tag"><span className="cut">{children}</span><button type="button" className="chip-x" title={label} aria-label={label} onClick={onRemove}><Icon name="x" size={12} /></button></div>
);

/** 진행 단계 요약. 펴면 목록 — 곁칸 단계 탭과 같은 것. */
function StepsTray({ steps }: { steps: StepItem[] }) {
  if (steps.length === 0) return null;
  const done = steps.filter((s) => s.status === "completed").length;
  const now = steps.find((s) => s.status === "in_progress");
  return (
    <details className="tray">
      <summary>단계 {done}/{steps.length}{now ? ` · 지금: ${now.subject}` : done === steps.length ? " · 모두 끝남" : ""}</summary>
      <ol>{steps.map((s) => <li key={s.id} className={s.status}>{s.subject}</li>)}</ol>
    </details>
  );
}

/** 앱이 꺼졌거나 실행이 시작하지 못했거나 도중에 끝나 남은 말: 하나씩 보내기 · 지우기. */
function Unsent({ room, items }: { room: string; items: QueuedMessage[] }) {
  const { busy, error, run } = useAction(room);
  return (
    <section className="unsent" aria-label="보내지 못한 말">
      <div className="muted">보내지 못한 말 {items.length} — 앱이나 답이 끊기거나 시작하지 못해 남은 말이에요. 저절로 보내지 않아요.</div>
      <ul>
        {items.map((q) => {
          const text = displayText(q.text);
          return (
            <li key={q.id} title={text.slice(0, 500)}>
              <span className="cut">{text.slice(0, 300).replace(/\s+/g, " ").trim()}</span>
              {q.unsure && <span className="unsure" title="보내는 중에 앱이나 답이 끊겼어요. 대화에 이 말이 있는지 보고 고르세요.">보냈는지 확실하지 않아요</span>}
              <button type="button" className="link" disabled={busy} onClick={() => void run("SendUnsent", { queued: q.id })}>보내기</button>
              <button type="button" className="link" disabled={busy} onClick={() => void run("DropUnsent", { queued: q.id })}>지우기</button>
            </li>
          );
        })}
      </ul>
      {error && <div className="error-line" role="alert">{error}</div>}
    </section>
  );
}

/** 곧 읽을 말(답하는 중에 넣음)과 턴이 끝나기를 기다리는 말: 하나씩 넣기 · 지금 보내기 · 취소. 까닭은 입력칸에 — 그 사이 읽혔으면 이 칸은 사라진다. */
function Queue({ room, items, canSteer, onError }: { room: string; items: WaitingMessage[]; canSteer: boolean; onError: (text: string | null) => void }) {
  const [busy, setBusy] = useState(false);
  const run = async (handler: string, q: WaitingMessage) => {
    setBusy(true);
    onError(null);
    try { await post(room, handler, { queued: q.id }); } catch (e) { onError(errorText(e)); } finally { setBusy(false); }
  };
  const chip = (q: WaitingMessage) => {
    const text = displayText(q.text);
    const line = text.replace(/\s+/g, " ").trim();
    return (
      <span key={q.id} className="chip queued" title={text.slice(0, 500)}>
        <span className="cut">{line.length > 40 ? `${line.slice(0, 40)}…` : line}</span>
        {!q.steered && canSteer && q.canSteer && <button type="button" className="link" disabled={busy} title={`답을 멈추지 않고 이 말을 넣어요. ${SteerWhen}`} onClick={() => void run("SteerQueued", q)}>끼어들기</button>}
        {!q.steered && <button type="button" className="link" disabled={busy} title="답을 멈추고 이 말을 바로 보내요" onClick={() => void run("SendNow", q)}>멈추고 보내기</button>}
        <button type="button" className="chip-x" disabled={busy} title="이 말 취소" aria-label="이 말 취소" onClick={() => void run("CancelQueued", q)}><Icon name="x" size={12} /></button>
      </span>
    );
  };
  const soon = items.filter((q) => q.steered), later = items.filter((q) => !q.steered);
  return (
    <>
      {soon.length > 0 && <div className="queue"><span className="muted" title={SteerWhen}>곧 읽을 말 {soon.length}</span>{soon.map(chip)}{!mini && <span className="muted">{SteerWhen}</span>}</div>}
      {later.length > 0 && <div className="queue"><span className="muted">기다리는 말 {later.length}</span>{later.map(chip)}</div>}
    </>
  );
}

const switches = [
  { key: "planNext", handler: "PlanNext", name: "계획 먼저", title: "다음 말은 먼저 계획을 세워 카드로 물어요. 승인하면 바로 진행하고 스위치는 꺼져요." },
  { key: "askRunMode", handler: "AskRunMode", name: "외부 요청 전에 묻기", title: "외부 에이전트를 부를 때마다 카드로 물어요. 모델 · 강도를 바꿔 허용할 수 있어요 (다음 실행부터)." },
  { key: "chrome", handler: "Chrome", name: "Chrome 쓰기", title: "로그인된 내 실제 Chrome을 지휘자가 열고 읽고 눌러요. 켜면 다음 실행부터, 끄면 지금 턴도 멈춰요." },
  { key: "peers", handler: "Peers", name: "다른 세션과 대화", title: "이 PC의 다른 Claude 세션과 말을 주고받아요. 보낼 때마다 카드로 묻고, 켠 방만 말을 받아요 (다음 실행부터)." },
  { key: "rnd", handler: "Rnd", name: "RND 사이클", title: "승인한 연구 주제를 내가 없어도 이어 가요. 켠 동안 외부 요청 가운데 rnd_main만 카드 없이 나가고(모든 방 합쳐 하루 12번), 쉬는 동안 대화를 미리 요약하지 않아요." },
  { key: "project", handler: "Project", name: "프로젝트", title: "이 방을 작업 폴더의 총괄로 써요. 오래 걸리는 일은 작업방에 맡기고, 작업방을 열고 글을 보내는 것을 조건 안에서 카드 없이 해요." },
] as const;

const projectAsk = "이 방을 이 작업 폴더의 프로젝트(총괄)로 쓸까요?\n\n"
  + "켜면 지휘자가 이런 일을 묻지 않고 해요.\n"
  + "· 같은 폴더 · 같은 모델 · 새 워크트리로 작업방 열기\n"
  + "· 작업방에 글 보내기\n"
  + "· 끝난 작업방의 커밋을 시험한 뒤 이 PC의 main에 합치기 (push는 하지 않아요)\n"
  + "함께 일하는 작업방은 3개, 열기와 보내기는 모든 프로젝트를 합쳐 하루 40번까지예요. 벗어나면 지금처럼 카드로 물어요.\n\n"
  + "작업방의 명령도 이 방처럼 묻지 않고 돌아요. 이 방의 추론 강도는 medium으로 바뀌어요.";

function Switches({ room, chat, askRest, onPatch, onSwitched, onError }: { room: string; chat: ChatJson; askRest: AskRest; onPatch: (saved: Partial<ChatJson>) => void; onSwitched: () => void; onError: (text: string | null) => void }) {
  const [saving, setSaving] = useState<string | null>(null);
  const toggle = async (s: (typeof switches)[number], on: boolean) => {
    if (s.key === "project" && on && !confirm(projectAsk)) return;
    // 계획 먼저를 끄는 것과 RND 사이클 · 프로젝트는 돌던 실행을 이어 쓴다
    const endRest = s.key === "rnd" || s.key === "project" || (s.key === "planNext" && !on) ? async () => {} : askRest();
    if (!endRest) return;
    setSaving(s.key);
    onError(null);
    onPatch({ [s.key]: { on } });
    try {
      await post(room, s.handler, { on: String(on) });
      await endRest().catch((e: unknown) => onError(`설정은 바꿨지만 백그라운드 작업을 끝내지 못했어요 — ${errorText(e)}`));
    } catch (e) {
      onPatch({ [s.key]: { on: !on } });
      onError(errorText(e));
    } finally {
      setSaving(null);
      onSwitched(); // 저장된 값으로 맞춘다 — 누르기 전에 떠난 늦은 답도 버려진다
    }
  };
  return switches.map((s) => {
    const value = (!phone || s.key === "planNext") && chat[s.key];
    return value && (
      <button key={s.key} type="button" role="switch" aria-checked={value.on} className="switch-chip" title={s.title} disabled={saving === s.key} onClick={() => void toggle(s, !value.on)}>{s.name}</button>
    );
  });
}

interface Command { name: string; hint: string | null; kind: string; description: string | null }
interface Snippet { name: string; text: string }
interface Choice { key: string; label: string; kind: string; desc: string; text: string; exact: string }

const kindNames: Record<string, string> = { command: "명령", skill: "스킬", builtin: "기본", terminal: "터미널" };

/** 이름 앞이 맞는 것 먼저, 그다음 가운데가 맞는 것. */
function ranked<T extends { name: string }>(list: T[], q: string): T[] {
  const at = (c: T) => c.name.toLowerCase().indexOf(q);
  return [...list.filter((c) => at(c) === 0), ...list.filter((c) => at(c) > 0)].slice(0, 8);
}

function choicesFor(text: string, commands: Command[], snippets: Snippet[]): Choice[] {
  // '/' 뒤가 이름에 쓰는 글자뿐일 때만 — 경로("/c/Users…")를 쓸 때는 열지 않는다
  if (/^\/[A-Za-z0-9:._-]*$/.test(text)) {
    return ranked(commands, text.slice(1).toLowerCase()).map((c) => ({ key: `/${c.name}`, label: `/${c.name}${c.hint ? ` ${c.hint}` : ""}`, kind: kindNames[c.kind] ?? c.kind, desc: c.description ?? "", text: `/${c.name} `, exact: `/${c.name}` }));
  }
  if (/^;[^\n]*$/.test(text)) {
    return ranked(snippets, text.slice(1).trim().toLowerCase()).map((s) => ({ key: `;${s.name}`, label: `;${s.name}`, kind: "상용구", desc: s.text, text: s.text, exact: "" }));
  }
  return [];
}

/** 입력칸 위 '/' 명령 · ';' 상용구 목록. 고르면 글만 넣는다 (보내지 않는다). */
function useCommandList(room: string, refresh: number, text: string, onInsert: (text: string) => void) {
  const { data } = useRoomJson<{ commands: Command[]; snippets: Snippet[] }>(room, "Commands", true, refresh);
  const [index, setIndex] = useState(0);
  const [closed, setClosed] = useState(false); // 고른 뒤 · Esc · 입력칸을 떠난 뒤 — 다시 고칠 때까지
  const usable = (c: Command) => !phone || !/^(clear|reset|new|model|effort|btw)$/.test(c.name); // 앱이 처리하는 명령은 폰에서 막혔다
  const shown = closed || !data ? [] : choicesFor(text, data.commands.filter(usable), data.snippets);
  const at = Math.min(index, shown.length - 1);
  const chosen = useRef<HTMLDivElement>(null);
  useEffect(() => { chosen.current?.scrollIntoView({ block: "nearest" }); }, [at]);
  const pick = (c: Choice) => { setClosed(true); onInsert(c.text); };
  const onKey = (e: KeyboardEvent): boolean => {
    const c = shown[at];
    if (!c) return false;
    if (e.key === "ArrowDown" || e.key === "ArrowUp") setIndex((at + (e.key === "ArrowDown" ? 1 : shown.length - 1)) % shown.length);
    else if (e.key === "Escape") { e.stopPropagation(); setClosed(true); }
    else if (e.key === "Tab" || (e.key === "Enter" && !e.shiftKey && text !== c.exact)) pick(c); // 이름을 다 쳤으면 Enter는 보내기
    else return false;
    e.preventDefault();
    return true;
  };
  const view = shown.length > 0 && (
    <div className="cmd-list" role="listbox" id="cmd-list" aria-label="명령 · 상용구">
      {shown.map((c, i) => (
        <div key={c.key} ref={i === at ? chosen : null} id={`cmd-${i}`} role="option" aria-selected={i === at} className="cmd-item" onMouseDown={(e) => { e.preventDefault(); pick(c); }}>
          <span className="mono">{c.label}</span><span className="badge">{c.kind}</span><span className="muted cut">{c.desc}</span>
        </div>
      ))}
    </div>
  );
  const aria = shown.length > 0 ? { "aria-controls": "cmd-list", "aria-activedescendant": `cmd-${at}` } : {};
  return { view, aria, onKey, close: () => setClosed(true), reopen: () => { setClosed(false); setIndex(0); } };
}
