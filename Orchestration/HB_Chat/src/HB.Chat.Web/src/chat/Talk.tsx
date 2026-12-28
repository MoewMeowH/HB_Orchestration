import { memo, use, useCallback, useEffect, useEffectEvent, useLayoutEffect, useMemo, useRef, useState, useSyncExternalStore, type KeyboardEvent, type MouseEvent, type ReactNode, type RefObject } from "react";
import type { TurnChangesJson, ChatJson, MessageJson, UndoOutcome, UndoPreview } from "../api-types";
import type { Card } from "../cards/cards";
import { TrustLine } from "../cards/TrustLine";
import { post } from "../shared/api";
import { MenuContext, type MenuItems } from "../shared/ContextMenu";
import { copyCode } from "../shared/copyCode";
import { mini, phone } from "../shared/nav";
import { Shot } from "../shared/Shot";
import { goHeading } from "../side/docLinks";
import { CutLine } from "./Cut";
import { UnityCheckLine } from "./UnityCheck";
import { clearOffered, offerDraft, type Quote } from "./draft";
import { preparing, withSource } from "./enrich";
import { hideTags } from "./live";
import { MovedContext } from "./DocCard";
import { useFileMenu } from "./fileMenu";
import { fileAt, useFileRefs, type FileAt } from "./fileRefs";
import { paint, unpaint, type Spot } from "./Find";
import { BackgroundLine, Item, LiveItems, type People } from "./LiveItems";
import { asks, Message } from "./Messages";
import type { OutsideAi } from "./OutsideAsk";
import { allAsks, AsksContext, lastThreads } from "./OutsideCard";
import { RunContext } from "./RunCmd";
import type { ChatState, ChatStore, Kept } from "./store";
import { askUndo, UndoDialog, UndoneLine } from "./Undo";

const NearBottom = 120, NearTop = 300, HitMs = 2500, QuoteChars = 300, PickedChars = 2000, ReaskMs = 3000;
const AwayMs = 3 * 60_000; // 화면을 이만큼 만지지 않았으면 자리를 비운 것으로 본다
const NotYet = "아직 진행 중인 답 안에 있어요. 답이 끝난 뒤 다시 누르세요.";

const findSpot = (box: Element, to: Spot) => box.querySelector(to.key ? `[data-key="${to.key}"]` : `[data-line="${to.line}"]`);

/** 대화 상태의 한 칸만 본다 — 글이 흐르는 동안 그 칸이 그대로면 다시 그리지 않는다. */
export function useChat<T>(store: ChatStore, pick: (s: ChatState) => T): T {
  return useSyncExternalStore(store.subscribe, () => pick(store.snapshot()));
}

interface TalkProps {
  store: ChatStore; room: string; chat: ChatJson | null; cards: Card[]; trust: boolean; reveal: Spot | null; feed: RefObject<HTMLDivElement | null>; children: ReactNode;
  onClose: (id: string) => void; onQuote: (q: Quote) => void; onSideAsk: (q: Quote) => void; onOutsideAsk: (q: Quote) => void; onOutsideMore: (ais: OutsideAi[]) => void; onAttached: () => void; onSay: (text: string) => Promise<boolean>; onPick: (id: string) => void; onFile: (at: FileAt) => void; onRun: (id: string) => void;
  /** 마지막으로 파일이나 명령을 남긴 답. */
  changed: TurnChangesJson | undefined; onChanged: (answer: TurnChangesJson) => void;
}

/** 대화 칸: 기록 → 진행 중인 턴. 맨 아래를 보고 있으면 따라 내려가고, 위로 올리면 앞 말을 이어 받는다. */
export function Talk({ store, room, chat, cards, trust, reveal, feed, children, onClose, onQuote, onSideAsk, onOutsideAsk, onOutsideMore, onAttached, onSay, onPick, onFile, onRun, changed, onChanged }: TalkProps) {
  const s = useSyncExternalStore(store.subscribe, store.snapshot);
  const inner = useRef<HTMLDivElement>(null);
  const stick = useRef(true); // 맨 아래를 보고 있다
  const lastTop = useRef(0);
  const hold = useRef<{ el: Element; top: number } | null>(null); // 앞 말을 붙이기 전에 보던 말과 그 자리
  const [target, setTarget] = useState<Spot | null>(null);
  const [missed, setMissed] = useState<string | null>(null); // 검색 결과의 말까지 가지 못한 까닭
  const [shot, setShot] = useState<{ src: string; label: string } | null>(null);
  const [undoing, setUndoing] = useState<Promise<UndoPreview> | null>(null); // 되돌리기 확인 창
  const [undoWarning, setUndoWarning] = useState<string | null>(null);

  const [asked, setAsked] = useState<string | null>(null); // 답 아래 단추를 누른 답 — 두 번 보내지 않게
  useEffect(() => { if (!s.busy) setAsked(null); }, [s.busy]); // 답 없이 끝났으면 다시 누를 수 있다

  const toEnd = useCallback((box: HTMLElement) => {
    box.scrollTop = box.scrollHeight;
    lastTop.current = box.scrollTop;
  }, []);

  useEffect(() => {
    store.onPrepend = () => {
      const box = feed.current!;
      const top = box.getBoundingClientRect().top;
      const el = [...box.querySelectorAll(".history > *")].find((e) => e.getBoundingClientRect().bottom > top);
      if (!el) return;
      box.style.overflowAnchor = "none"; // 브라우저도 자리를 맞추면 두 번 움직인다
      hold.current = { el, top: el.getBoundingClientRect().top };
    };
    return () => { store.onPrepend = () => {}; };
  }, [store, feed]);
  useLayoutEffect(() => {
    const box = feed.current!;
    const held = hold.current;
    if (held) {
      hold.current = null;
      if (held.el.isConnected) box.scrollTop += held.el.getBoundingClientRect().top - held.top;
      requestAnimationFrame(() => { box.style.overflowAnchor = ""; });
    } else if (stick.current) toEnd(box);
  }, [s.items, feed, toEnd]);
  useEffect(() => { // 칸이 다 차지 않으면 스크롤이 없어 위로 올릴 수 없다 — 찰 때까지 이어 받는다
    const box = feed.current!;
    if (s.hasMore && box.clientHeight > 0 && box.scrollHeight <= box.clientHeight + NearTop) void store.loadOlder();
  }, [s.items, s.hasMore, store, feed]);
  useEffect(() => { // 글 · 그림 · 위젯이 늘어나거나 창 크기가 바뀌어도 맨 아래를 지킨다
    const box = feed.current!;
    const watch = new ResizeObserver(() => { if (stick.current) toEnd(box); });
    watch.observe(box);
    watch.observe(inner.current!);
    return () => watch.disconnect();
  }, [feed, toEnd]);

  // ---- 읽음 표시: 맨 아래를 보고 있고 창이 보일 때 마지막 줄을 보낸다 (앞으로만). 띄워 둔 채 자리를 비웠으면 돌아와 만질 때 보낸다 — 그 사이 끝난 답을 폰에 알리게 ----
  const readUpTo = chat?.readUpTo;
  const sent = useRef(-1);
  const readTimer = useRef<ReturnType<typeof setTimeout>>(undefined);
  const touched = useRef(0); // 이 화면을 마지막으로 만진 때
  const ended = useRef(true); // 턴이 끝난 뒤 아직 보내지 않았다 — 글 없이 실패하면 새 줄이 없어도 보았다고 알려야 폰이 울리지 않는다
  const markRead = useCallback(() => {
    const line = store.snapshot().lastLine;
    if (readUpTo === undefined || document.hidden || !stick.current || Date.now() - touched.current > AwayMs || line < 0 || (!ended.current && line <= Math.max(sent.current, readUpTo))) return;
    const before = sent.current;
    sent.current = line;
    ended.current = false;
    post(room, "MarkRead", { line: String(line) }).catch(() => { ended.current = true; if (sent.current === line) sent.current = before; }); // 다음 기회에 다시
  }, [store, room, readUpTo]);
  useEffect(() => { touched.current = Date.now(); }, [room]);
  useEffect(() => { if (!s.busy) ended.current = true; }, [s.busy]);
  useEffect(() => {
    const touch = () => {
      const away = Date.now() - touched.current > AwayMs;
      touched.current = Date.now();
      if (away) markRead();
    };
    const seen = () => { touched.current = Date.now(); markRead(); };
    const how = ["pointermove", "pointerdown", "wheel", "keydown"];
    how.forEach((name) => addEventListener(name, touch, { passive: true, capture: true }));
    document.addEventListener("visibilitychange", seen);
    return () => { how.forEach((name) => removeEventListener(name, touch, { capture: true })); document.removeEventListener("visibilitychange", seen); clearTimeout(readTimer.current); };
  }, [markRead]);
  useEffect(() => {
    if (s.lastLine < sent.current) sent.current = -1; // 답을 되돌렸다 — 다음 답은 앞서 보낸 줄보다 앞에 온다
    markRead();
  }, [markRead, s.lastLine, s.busy]);
  const onScroll = () => {
    const box = feed.current!;
    // 스크롤 알림은 한 박자 늦게 온다 — 그 사이 글이 더 늘었을 수 있어, 위로 올렸을 때만 따라가기를 멈춘다
    if (box.scrollTop + box.clientHeight >= box.scrollHeight - NearBottom) stick.current = true;
    else if (box.scrollTop < lastTop.current) stick.current = false;
    lastTop.current = box.scrollTop;
    if (box.scrollTop < NearTop && s.hasMore) void store.loadOlder();
    clearTimeout(readTimer.current);
    readTimer.current = setTimeout(markRead, 300);
  };
  const onMoved = useCallback(() => { // 문서를 펼치면 늘어난 끝이 아니라 보던 자리에 머물고, 접어서 다시 맨 아래면 이어서 따라간다
    const box = feed.current!;
    stick.current = box.scrollTop + box.clientHeight >= box.scrollHeight - NearBottom;
    markRead();
  }, [feed, markRead]);

  // ---- 검색 결과로 가기 ----
  useEffect(() => {
    if (!reveal || !s.loaded) return;
    let gone = false;
    setMissed(null);
    const { line } = reveal;
    // 진행 칸에 이미 보이는 실행의 line은 아직 화면에 없는 다음 말의 줄이다
    const here = line == null || (reveal.key && findSpot(inner.current!, reveal)) ? Promise.resolve(true) : store.reach(line);
    void here.then((ok) => {
      if (gone) return;
      if (ok) setTarget(reveal);
      else setMissed(store.snapshot().busy && line! > store.snapshot().lastLine ? NotYet : "찾은 말까지 가지 못했어요. 검색 결과를 다시 누르세요.");
    });
    return () => { gone = true; unpaint(); };
  }, [reveal, s.loaded, store]);
  const hitTimer = useRef<ReturnType<typeof setTimeout>>(undefined);
  const showTarget = useEffectEvent(() => {
    if (!target) return;
    const el = findSpot(inner.current!, target);
    if (!el) {
      if (!target.key || (target.line != null && !s.items.some((m) => m.line === target.line))) return; // 받아 온 앞 쪽이 아직 그려지지 않았다 — 그린 뒤 다시 온다
      setTarget(null); // 방금 고른 답은 턴이 끝나야 말풍선이 된다
      setMissed(NotYet);
      return;
    }
    setTarget(null);
    stick.current = false;
    const body = el.querySelector(".body") ?? el;
    const goWord = () => { // 긴 말이면 가운데가 아니라 그 글이 있는 곳으로
      const word = target.word ? paint(body, target.word) : null;
      if (!word) return false;
      const box = feed.current!, at = word.getBoundingClientRect(), top = box.getBoundingClientRect().top;
      box.scrollTop += at.top - top - (box.clientHeight - at.height) / 2;
      return true;
    };
    if (goWord()) { // 색칠 · 수식을 처음 받는 중이면 다 그린 뒤 다시 — 그리면서 칠한 글자가 새것으로 바뀐다
      const mark = CSS.highlights.get("find");
      void preparing(body.innerHTML)?.then(() => { if (CSS.highlights.get("find") === mark) goWord(); }); // 그새 찾기를 닫았거나 다른 말로 갔으면 그대로 둔다
    } else {
      const fold = el.querySelector<HTMLDetailsElement>("details.long");
      if (fold) fold.open = true;
      el.scrollIntoView({ block: el.clientHeight > feed.current!.clientHeight ? "start" : "center" });
    }
    clearTimeout(hitTimer.current);
    inner.current!.querySelectorAll(".hit").forEach((e) => e.classList.remove("hit"));
    el.classList.add("hit");
    hitTimer.current = setTimeout(() => el.classList.remove("hit"), HitMs);
  });
  useEffect(() => showTarget(), [target, s.items]);

  useFileRefs(room, inner, [room, s.items, s.trailing, s.kept, s.live.filter((i) => i.kind === "run").length]);
  const shellBusy = s.live.some((i) => i.kind === "shell" && !i.state);
  const canSay = !!chat && chat.trashDays == null, canRun = canSay && !phone;
  const runs = useMemo(() => (canRun ? { room, busy: shellBusy, onRan: () => { feed.current!.scrollTop = feed.current!.scrollHeight; } } : null), [canRun, room, shellBusy, feed]);

  const { items, trailing } = s;
  const threads = useMemo(() => lastThreads(allAsks([...items, ...trailing], s.asks)), [items, trailing, s.asks]);
  const canAsk = !!chat?.canAskOutside, maxAttached = canSay ? chat.maxAttachments : 0;
  const outsides = useMemo(() => ({ asks: s.asks, threads, canAsk, maxAttached, onAttached }), [s.asks, threads, canAsk, maxAttached, onAttached]);

  const onKeyDown = (e: KeyboardEvent) => { // 인라인 코드에 단 파일 표시 — 링크(a)는 브라우저가 누르기로 바꿔 준다
    const file = e.key === "Enter" && !(e.target as Element).matches("a") && fileAt(e.target as Element);
    if (file) { e.preventDefault(); onFile(file); }
  };
  const onClick = (e: MouseEvent) => {
    const at = e.target as Element;
    if (at.closest(".docs-body")) return; // 문서 카드가 스스로 처리한다
    if (copyCode(at)) return;
    const reply = at.closest(".reply")?.closest(".msg, .relay");
    if (reply) { const q = quoteOf(reply); if (q) onQuote(q); return; }
    if (at.closest(".ask-out")) { const q = wholeOf(at.closest(".msg")!); if (q) onOutsideAsk(q); return; }
    const more = at.closest<HTMLElement>("[data-ais]")?.dataset.ais;
    if (more) { onOutsideMore(more.split(" ") as OutsideAi[]); return; }
    if (at.closest(".undo")) { setUndoing(askUndo(room)); return; }
    const say = asks[Number(at.closest<HTMLElement>("[data-say]")?.dataset.say)];
    if (say) {
      const key = at.closest<HTMLElement>("[data-ask]")!.dataset.ask!, free = () => setAsked((now) => (now === key ? null : now));
      setAsked(key);
      void onSay(say[1]).then((ok) => {
        if (!ok) free();
        else setTimeout(() => { if (!store.snapshot().busy) free(); }, ReaskMs); // 시작하자마자 실패했거나 연결이 끊긴 사이 끝나면 도는 것을 보지 못한다
      });
      return;
    }
    if (at.closest(".answer-acts .made")) { onChanged(changed!); return; }
    const run = at.closest<HTMLElement>("[data-run]")?.dataset.run;
    if (run) { onRun(run); return; }
    const file = fileAt(at);
    if (file) { e.preventDefault(); if (getSelection()?.isCollapsed !== false) onFile(file); return; } // 글을 끌어 고른 것은 누르기가 아니다
    const link = at.closest("a");
    if (!link || e.ctrlKey || e.metaKey || e.shiftKey) return; // 새 탭으로 열기는 그대로
    const href = link.getAttribute("href") ?? "";
    const image = link.matches(".note-shot, .attach, .shown-pic") ? link.querySelector("img") : null;
    if (link.dataset.open) onPick(link.dataset.open);
    else if (image) setShot({ src: link.href, label: image.alt || "첨부 그림" });
    else if (href.startsWith("#md-")) goHeading(link, href); // 다른 말풍선의 같은 제목으로 가지 않게
    else if (!link.closest(".live-text, .outside-card") || /^[a-z][a-z0-9+.-]*:/i.test(href)) return; // 흐르는 글의 파일 링크는 아직 확인하지 않았고 밖에 물은 답의 것은 이 폴더의 파일이 아니라 갈 곳이 없다
    e.preventDefault();
  };

  /** 말풍선 통째 — 자르지 않은 원문 Markdown. 원문이 아직 없으면(답하는 중) 화면의 글. */
  const wholeOf = (msg: HTMLElement): Quote | null => {
    const { key, line, ask, ai } = msg.dataset;
    const answer = ask && allAsks([...s.items, ...s.trailing], s.asks).find((a) => a.id === ask)?.answers.find((a) => a.ai === ai);
    if (answer) return answer.text.trim() ? { ...saidBy(msg), text: answer.text.trim() } : null;
    const m = [...s.items, ...s.trailing, ...s.live.flatMap((i) => (i.kind === "run" ? [i.run] : []))]
      .find((m) => m.raw && (key ? m.key === key : m.kind !== "run" && String(m.line) === line)); // 끼운 실행의 line은 다음 말의 줄이다
    const text = m ? hideTags(m.raw!).trim() : bodyText(msg);
    return text ? { ...saidBy(msg), text } : null;
  };

  const menus = use(MenuContext);
  const fileMenu = useFileMenu(room);
  const onContextMenu = (e: MouseEvent) => {
    const at = e.target as Element;
    const msg = at.closest<HTMLElement>(".msg, .relay");
    if (!msg) return;
    const picked = getSelection();
    const pickedPart = pickedText(msg);
    const quote = pickedPart ? { ...saidBy(msg), text: cutTo(pickedPart, PickedChars) } : null;
    const copy: MenuItems = [
      picked && !picked.isCollapsed && picked.containsNode(msg, true) && { name: "고른 글 복사", run: () => { document.execCommand("copy"); } }, // Ctrl+C와 같게 — 수식 · 표도 그대로
      quote && { name: "고른 글 인용", run: () => onQuote(quote) },
    ];
    const file = fileAt(at);
    if (file) { fileMenu(e, { ...file, view: mini ? undefined : () => onFile(file), before: copy }); return; }
    if (at.closest("a[href], img, canvas, svg")) return; // 링크 · 그림은 브라우저 메뉴 (새 탭 · 그림 저장)
    const press = (name: string, button: string) => msg.querySelector(button) && { name, run: () => {
      const now = msg.isConnected && msg.querySelector<HTMLElement>(button); // 메뉴를 띄워 둔 사이 새 답이 시작되면 단추가 사라진다
      if (now) now.click();
      else alert(`${name} — 그 사이 대화가 바뀌어 하지 못했어요. 메뉴를 다시 열어 보세요.`);
    } };
    const aside = chat?.codex || phone ? null : quote ?? quoteOf(msg);
    const outside = !chat?.canAskOutside ? null : pickedPart ? { ...saidBy(msg), text: pickedPart } : wholeOf(msg);
    menus.open(e, [...copy, press("원문 복사", ".copy-raw"), press("답장", ".reply"), aside && { name: "옆에서 묻기", run: () => onSideAsk(aside) }, outside && { name: "밖에 물어보기", run: () => onOutsideAsk(outside) }, "-", press("되돌리기", ".undo")]);
  };

  const undone = (done: UndoOutcome) => {
    setUndoWarning(done.warning ?? null);
    if (done.prompt) offerDraft(room, done.prompt, done.step);
  };
  const redone = (done: UndoOutcome) => {
    setUndoWarning(done.warning ?? null);
    clearOffered(room, done.step);
  };

  const people: People = chat;
  const last = s.live.at(-1);
  const typing = s.busy && !cards.some((c) => !c.done) && (s.compacting || !(last?.kind === "talk" && last.text));
  const blank = s.loaded && !s.busy && s.items.length + s.trailing.length + s.live.length + s.kept.length === 0;
  return (
    <div className="feed" ref={feed} onScroll={onScroll} onClick={onClick} onKeyDown={onKeyDown} onContextMenu={onContextMenu}>
      <div className="feed-in" ref={inner}>
        {missed && <div className="banner warn reach-fail" role="alert">{missed} <button type="button" className="btn" onClick={() => setMissed(null)}>닫기</button></div>}
        {children}
        {s.error && <div className="banner err" role="alert">{s.error} <button type="button" className="btn" onClick={store.refresh}>다시 받기</button></div>}
        {s.hasMore && <button type="button" className="older" onClick={() => void store.loadOlder()}>{s.olderFailed ? "앞 말을 받지 못했어요 — 다시 받기" : "앞 말 50개 더 보기 (위로 올려도 돼요)"}</button>}
        {blank && cards.length === 0 && <p className="empty">아직 대화가 없어요. 아래에 첫 말을 쓰세요.</p>}
        <MovedContext value={onMoved}><AsksContext value={outsides}>
          <RunContext value={runs}><History items={s.items} trailing={s.trailing} kept={s.kept} room={room} people={people} undoLine={s.busy || phone ? null : s.undoLine} ask={canSay && !s.busy} outside={!!chat?.canAskOutside && !s.busy} asked={asked} made={s.busy || !changed || changed.line !== s.undoLine ? "" : madeText(changed)} /></RunContext>
          <LiveItems room={room} items={s.live} cards={cards} people={people} busy={s.busy} typing={typing} compacting={s.compacting} movedAt={s.movedAt} onClose={onClose} />
        </AsksContext></MovedContext>
        {s.undone && !s.busy && <UndoneLine room={room} undone={s.undone} onDone={redone} />}
        {s.cut && !s.busy && <CutLine key={s.cut.id} room={room} cut={s.cut} />}
        {s.unity && !s.busy && <UnityCheckLine key={s.unity.id} room={room} line={s.unity} />}
        {undoWarning && <div className="banner warn undo-warning" role="alert">{undoWarning} <button type="button" className="btn" onClick={() => setUndoWarning(null)}>닫기</button></div>}
        {trust && <TrustLine room={room} />}
        {s.background.length > 0 && <BackgroundLine room={room} tasks={s.background} />}
      </div>
      {undoing && <UndoDialog room={room} plan={undoing} onClose={() => setUndoing(null)} onDone={undone} />}
      {shot && <Shot src={shot.src} label={shot.label} onClose={() => setShot(null)} />}
    </div>
  );
}

/** 세션 기록 + 기록에 없는 말(그때 자리에). 글이 흐르는 동안에는 다시 그리지 않는다. */
const History = memo(function History({ items, trailing, kept, room, people, undoLine, ask, outside, asked, made }: { items: MessageJson[]; trailing: MessageJson[]; kept: Kept[]; room: string; people: People; undoLine: number | null; ask: boolean; outside: boolean; asked: string | null; made: string }) {
  const left = [...kept];
  // 되돌리기 단추는 마지막 답에, 답이 없으면(중지 · 실패) 그 내 말에
  const undo = undoLine === null ? undefined : (items.findLast((m) => m.kind === "conductor" && !m.narration && (m.line ?? -1) > undoLine) ?? items.find((m) => m.line === undoLine))?.key;
  // 다시 부탁하기는 답에만, 바꾼 파일은 되돌리기처럼 답이 없으면 그 내 말에
  const last = ask || made ? [...items, ...trailing].findLast((m) => m.kind === "user" || (m.kind === "conductor" && !m.narration)) : undefined;
  const actsOf = (m: MessageJson) => (m !== last ? {} : { ask: ask && m.kind === "conductor" ? (m.key === asked ? "sent" as const : "on" as const) : undefined, made, outside: outside && m.kind === "conductor" });
  const rows: ReactNode[] = [];
  const put = (k: Kept) => rows.push(<Item key={k.item.key} i={k.item} room={room} people={people} />);
  for (const m of items) {
    while (left[0] && (m.line ?? -1) > left[0].after) put(left.shift()!);
    rows.push(<Message key={m.key} m={m} room={room} undo={m.key === undo} {...actsOf(m)} />);
  }
  trailing.forEach((m) => rows.push(<Message key={m.key} m={m} room={room} {...actsOf(m)} />));
  left.forEach(put);
  return <div className="history">{rows}</div>;
});

const madeText = (a: TurnChangesJson) => {
  const files = a.files.length + a.hidden;
  return [files > 0 && `바꾼 파일 ${files}개`, a.commands > 0 && `명령 ${a.commands}개`].filter(Boolean).join(" · ");
};

/** 이름은 프로필이 아니라 고정 — 인용은 지휘자에게 가는 글이다. 외부 · 서브에이전트의 답은 그 이름으로. */
const saidBy = (msg: Element) => ({
  who: msg.matches(".relay") ? msg.getAttribute("aria-label")! : msg.matches(".user") ? "나" : msg.matches(".conductor") ? "지휘자" : msg.querySelector(".who b")!.textContent,
  when: ((msg.closest(".outside-card") ?? msg).querySelector(".who .when, :scope > .when")?.textContent ?? "").slice(0, 11),
});
const cutTo = (text: string, chars: number) => (text.length > chars ? `${text.slice(0, chars).replace(/[\uD800-\uDBFF]$/, "")}…` : text); // 이모지를 반으로 가르지 않게

/** 이 말풍선에서 고른 글. 걸쳐 고른 이웃 말 · 이름 줄 · 단추는 빼고, 수식은 원래 글로. */
function pickedText(msg: Element): string | null {
  const body = msg.querySelector(".body"), picked = getSelection();
  if (!body || !picked || picked.isCollapsed || !picked.containsNode(body, true)) return null;
  const { anchorNode, anchorOffset, focusNode, focusOffset } = picked;
  const range = picked.getRangeAt(0).cloneRange(), whole = document.createRange();
  whole.selectNodeContents(body);
  if (range.compareBoundaryPoints(Range.START_TO_START, whole) < 0) range.setStart(whole.startContainer, whole.startOffset);
  if (range.compareBoundaryPoints(Range.END_TO_END, whole) > 0) range.setEnd(whole.endContainer, whole.endOffset);
  const mathAt = (n: Node) => (n instanceof Element ? n : n.parentElement)?.closest(".math"); // 그려진 수식의 가운데는 원래 글의 어디인지 알 수 없다
  const from = mathAt(range.startContainer), to = mathAt(range.endContainer);
  if (from) range.setStartBefore(from);
  if (to) range.setEndAfter(to);
  picked.removeAllRanges();
  picked.addRange(range);
  const text = withSource(body, () => picked.toString().trim());
  picked.setBaseAndExtent(anchorNode!, anchorOffset, focusNode!, focusOffset);
  return text || null;
}

/** 말풍선 본문의 글. */
function bodyText(msg: Element): string | null {
  const body = msg.querySelector<HTMLElement>(".body");
  if (!body) return null;
  const folded = [...body.querySelectorAll<HTMLDetailsElement>("details.widget-code:not([open])")]; // 접힌 위젯 원문도 읽게 잠깐 편다
  folded.forEach((d) => { d.open = true; });
  const text = withSource(body, () => body.innerText.trim());
  folded.forEach((d) => { d.open = false; });
  return text;
}

/** 답장할 말. */
function quoteOf(msg: Element): Quote | null {
  const text = bodyText(msg);
  return text === null ? null : { ...saidBy(msg), text: cutTo(text, QuoteChars) };
}
