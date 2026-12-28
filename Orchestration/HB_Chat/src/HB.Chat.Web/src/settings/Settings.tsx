import { useCallback, useEffect, useMemo, useRef, useState, type KeyboardEvent } from "react";
import type { SettingsSummaryJson } from "../api-types";
import { fileSize } from "../shared/format";
import { Icon, type IconName } from "../shared/Icons";
import type { Go } from "../shared/nav";
import { heldHotkey, hotkeyIds, hotkeyOf, shortcutIds, useKeys, useSavedShortcuts, type Shortcut } from "../shared/shortcuts";
import { useJson } from "../shared/useRoomJson";
import { Connect } from "./Connect";
import { DataTab } from "./DataTab";
import { Decor } from "./Decor";
import { General, themeNames } from "./General";
import { Saved, Search, SectionTarget, type Found } from "./parts";
import { Shortcuts } from "./Shortcuts";
import { Work } from "./Work";

/** hint는 지금 상태를 아직 모를 때 이름 아래에 보일 것. */
const tabs = [
  { id: "general", name: "일반", icon: "sun", hint: "테마 · 알림 · 프로필", about: "화면 분위기, 알림, 말풍선 프로필, 자주 쓰는 지시를 정해요." },
  { id: "decor", name: "꾸미기", icon: "smile", hint: "스티커 팩 · 표정", about: "스티커 팩과 지휘자 표정을 정해요." },
  { id: "work", name: "작업", icon: "folder", hint: "폴더 · 쓰기 규칙 · Unity", about: "작업 폴더, 폴더 밖 쓰기, Chrome · Unity, 방 이름을 정해요." },
  { id: "connect", name: "연결", icon: "link", hint: "CLI · MCP · 폰", about: "CLI 도구, 카드 자가 시험, MCP 서버, 폰, Codex, 밖에 물어보기, 경로, agy를 점검해요." },
  { id: "keys", name: "단축키", icon: "keyboard", hint: "앱 · 전역 키", about: "이 앱에서 쓰는 키와, 다른 앱을 쓰는 중에도 듣는 키예요." },
  { id: "data", name: "데이터", icon: "database", hint: "zip으로 백업", about: "방 목록 · 대화 · 첨부 · 설정을 한 번에 백업해요." },
] as const satisfies { id: string; name: string; icon: IconName; hint: string; about: string }[];
type TabId = (typeof tabs)[number]["id"];
const tabKey = "hbchat.settingsTab";
const sections: Record<string, TabId> = { "cli-tools": "connect", cli: "connect", agy: "connect", phone: "connect", mcp: "connect", backup: "data" };

const asTab = (id: string | null) => tabs.find((t) => t.id === id)?.id;
const tabOf = (hash: string) => sections[hash.slice(1)] ?? (hash.startsWith("#tab-") ? asTab(hash.slice(5)) : undefined);

/** 찾는 낱말들. 아직 다 치지 않은 끝 자모(테ㅁ)는 뺀다 — 한글을 치는 동안 결과가 사라졌다 나타나지 않게. */
const wordsOf = (query: string) => query.toLowerCase().replace(/[ㄱ-ㅎㅏ-ㅣ]+$/, "").split(/\s+/).filter(Boolean);

/** 설정. place는 옮겨 올 때마다 새 객체 — 그때 주소 #이 가리키는 탭 · 섹션을 연다. */
export function Settings({ place, warn, onTheme, onRun, go }: { place: { hash: string }; warn: boolean; onTheme: () => void; onRun: (id: Shortcut) => void; go: Go }) {
  const [tab, setTab] = useState<TabId>(() => tabOf(place.hash) ?? asTab(localStorage.getItem(tabKey)) ?? "general");
  const [seen, setSeen] = useState(place);
  const [visited, setVisited] = useState<ReadonlySet<TabId>>(() => new Set([tab])); // 한 번 연 탭은 숨기기만 한다 — 쓰던 글이 남게
  const [query, setQuery] = useState("");
  const [words, setWords] = useState<string[]>([]);
  const [found, setFound] = useState<ReadonlyMap<string, Found>>(new Map());
  const [bytes, setBytes] = useState<number | null>(null); // 데이터 탭을 연 뒤에만 안다 — 재려면 백업할 파일을 모두 훑는다
  const [saves, setSaves] = useState(0);
  const searching = words.length > 0;
  const finding = query.trim() !== ""; // 다른 말로 바꾸는 동안에도 켜 둔다 — 꺼졌다 켜지면 모든 탭을 다시 받는다
  const find = (text: string) => {
    setQuery(text);
    const next = wordsOf(text);
    if (next.length || !text.trim()) setWords(next); // 자모만 친 동안은 앞의 결과를 둔다
  };
  const show = (id: TabId) => { setTab(id); find(""); if (!visited.has(id)) setVisited(new Set([...visited, id])); };
  if (seen !== place) {
    setSeen(place);
    const next = tabOf(place.hash);
    if (next) show(next);
  }
  if (searching && visited.size < tabs.length) setVisited(new Set(tabs.map((t) => t.id))); // 열지 않은 탭도 찾는다 — 찾기 시작할 때 한 번 받는다
  const tell = useCallback((key: string, what: Found | null) => setFound((now) => {
    if ((now.get(key) ?? null) === what) return now;
    const next = new Map(now);
    if (what) next.set(key, what); else next.delete(key);
    return next;
  }), []);
  const search = useMemo(() => ({ words, tell }), [words, tell]);
  const saved = useCallback(() => setSaves((n) => n + 1), []);
  const status = useStatus(`${tab}${saves}`, warn, bytes);

  const box = useRef<HTMLDivElement>(null);
  const input = useRef<HTMLInputElement>(null);
  const row = useRef<HTMLDivElement>(null);
  const asked = words.join(" ");
  useEffect(() => { if (asked) box.current!.closest(".page")!.scrollTop = 0; }, [asked]); // 아래쪽을 보다가 찾으면 결과가 위에 있다
  useEffect(() => { // 좁은 창에서는 분류가 가로로 밀린다 — 고른 것이 가려져 있지 않게 (scrollIntoView는 페이지까지 움직인다)
    const nav = row.current!, now = nav.children[tabs.findIndex((t) => t.id === tab)] as HTMLElement;
    nav.scrollLeft = now.offsetLeft - nav.offsetLeft - (nav.clientWidth - now.offsetWidth) / 2;
  }, [tab]);
  const pick = (id: TabId) => {
    show(id);
    localStorage.setItem(tabKey, id);
    history.replaceState(null, "", `/Settings#tab-${id}`);
    box.current!.closest(".page")!.scrollTop = 0;
  };
  const onKey = (e: KeyboardEvent) => {
    const at = tabs.findIndex((t) => t.id === tab);
    const step = { ArrowRight: 1, ArrowDown: 1, ArrowLeft: -1, ArrowUp: -1 }[e.key]; // 넓은 창에서는 세로, 좁은 창에서는 가로
    const next = step ? (at + step + tabs.length) % tabs.length : e.key === "Home" ? 0 : e.key === "End" ? tabs.length - 1 : -1;
    if (next < 0) return;
    e.preventDefault();
    pick(tabs[next]!.id);
    (row.current!.children[next] as HTMLElement).focus();
  };
  const body = (id: TabId) => {
    const active = finding || id === tab;
    switch (id) {
      case "general": return <General active={active} onTheme={onTheme} />;
      case "work": return <Work active={active} go={go} />;
      case "connect": return <Connect active={active} />;
      case "keys": return <Shortcuts onSaved={onTheme} onRun={onRun} />;
      case "decor": return <Decor active={active} />;
      case "data": return <DataTab active={active} onSize={setBytes} />;
    }
  };
  const all = [...found.values()];
  const hits = all.filter((f) => f === "hit").length;
  const result = `${hits ? `맞는 카드 ${hits}개` : all.includes("wait") ? "찾는 중…" : "맞는 설정이 없어요"}${hits && all.includes("wait") ? " · 더 찾는 중…" : ""}${all.includes("fail") ? " · 받지 못한 설정이 있어요" : ""}`;
  const endSearch = () => { find(""); input.current!.focus(); };
  return (
    <SectionTarget value={place}><Search value={search}><Saved value={saved}>
      <div className={searching ? "set searching" : "set"} ref={box}>
        <div className="set-top" role="search">
          <p className="muted note">지금 상태와 바꿀 것을 한눈에 봐요.</p>
          <div className="set-find">
            <Icon name="search" size={15} />
            <input ref={input} type="search" className="field" aria-label="설정 찾기" placeholder="설정 찾기 (예: 테마, Unity, MCP)" value={query} onChange={(e) => find(e.target.value)} />
            {query && <button type="button" className="find-x" title="지우기 (Esc)" aria-label="찾는 글 지우기" onClick={endSearch}><Icon name="x" size={14} /></button>}
          </div>
        </div>
        <div className="cat-nav" role="tablist" aria-label="설정 분류" ref={row} onKeyDown={onKey}>
          {tabs.map(({ id, name, icon, hint }) => {
            const { text, warns, why } = status[id];
            return (
              <button key={id} type="button" role="tab" id={`tab-btn-${id}`} aria-controls={`tab-${id}`} aria-selected={id === tab && !searching} tabIndex={id === tab ? 0 : -1} onClick={() => pick(id)}>
                <span className="cat-ico"><Icon name={icon} /></span>
                <span className="cat-text"><b>{name}</b><span className="cat-sub cut">{text ?? hint}</span></span>
                {warns > 0 && <span className="badge warn" title={why}>주의 {warns}</span>}
              </button>
            );
          })}
        </div>
        <div className="set-body">
          <div className="found-line" hidden={!searching}><span role="status">{searching && result}</span><button type="button" className="btn" onClick={endSearch}>찾기 닫기</button></div>
          {tabs.filter((t) => visited.has(t.id)).map(({ id, name, about }) => (
            <div key={id} className="set-panel" role="tabpanel" id={`tab-${id}`} aria-labelledby={`tab-btn-${id}`} hidden={!searching && id !== tab}>
              <div className="set-about"><h2>{name}</h2><p className="muted note">{about}</p></div>
              {body(id)}
            </div>
          ))}
        </div>
      </div>
    </Saved></Search></SectionTarget>
  );
}

interface Status { text?: string; warns: number; why?: string }

/** 분류마다 이름 아래에 보일 지금 상태. 요약을 아직 못 받았으면 text가 없다 — 짐작한 값을 보이지 않는다. */
function useStatus(refresh: string, cliWarn: boolean, bytes: number | null): Record<TabId, Status> {
  const { data: s } = useJson<SettingsSummaryJson>("/Settings?handler=SummaryJson", true, refresh);
  const keys = useKeys();
  const savedKeys = useSavedShortcuts();
  const held = hotkeyIds.filter((id) => hotkeyOf(id, savedKeys)).length;
  const failed = hotkeyIds.filter((id) => heldHotkey(id, savedKeys).error).length;
  const broken = "저장한 파일을 읽지 못한 것이 있어요";
  return {
    general: { text: s ? `${themeNames[s.theme] ?? s.theme} · 알림 글 ${s.notifyBody ? "켬" : "끔"}` : undefined, warns: s?.generalWarns ?? 0, why: broken },
    decor: { text: s?.pack, warns: 0 },
    work: { text: s ? `폴더 ${s.workspaces} · Unity ${s.unity} · ${s.asksOutside ? "묻기" : "그냥 허용"}` : undefined, warns: s?.workWarns ?? 0, why: broken },
    connect: {
      text: s ? `MCP ${s.mcp} · 폰 ${s.phones == null ? "꺼짐" : `${s.phones}대`}` : undefined, warns: (cliWarn ? 1 : 0) + (s?.connectWarns ?? 0),
      why: cliWarn ? "claude CLI 확인 필요" : "이 탭에 주의 표시가 있는 카드를 보세요",
    },
    keys: { text: `앱 ${shortcutIds.filter((id) => keys[id]).length} · 전역 ${held}`, warns: failed + (savedKeys.error ? 1 : 0), why: failed ? "등록하지 못한 전역 단축키가 있어요" : broken },
    data: { text: bytes === null ? undefined : `백업 ${fileSize(bytes)}`, warns: 0 },
  };
}
