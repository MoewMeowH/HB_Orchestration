import { useState } from "react";
import type { GeneralJson, ProfileRowJson, SnippetJson } from "../api-types";
import { More } from "../shared/rules";
import { useJson } from "../shared/useRoomJson";
import { avatarFile } from "./avatarFile";
import { AddForm, Badge, Loading, saveShown, Section, SwitchRow, usePick, useSave, Warn, type SetData, type TabProps } from "./parts";

/** 카드와 왼쪽 분류에 보일 짧은 이름. 여기 없는 테마는 서버가 준 이름으로. */
export const themeNames: Record<string, string> = { discord: "어둡게", light: "밝게", system: "시스템 따름" };
/** 테마마다 카드 그림의 색 (pages.css). */
const thumbs: Record<string, string> = { light: "light", system: "both" };
const themeOrder = ["discord", "light", "system"];

export function General({ active, onTheme }: TabProps & { onTheme: () => void }) {
  const { data, error, setData, reload } = useJson<GeneralJson>("/Settings?handler=GeneralJson", active, 0);
  const theme = useSave(reload);
  const notify = useSave(reload);
  const compact = useSave(reload);
  const pickTheme = usePick(theme, (value) => { if (data) void saveShown(theme, setData, { theme: data.theme }, { theme: value }, "Theme", { theme: value }).then((ok) => { if (ok) onTheme(); }); });
  if (!data) return <Loading error={error} onRetry={reload} />;
  const nameOf = (value: string) => themeNames[value] ?? data.themes.find((t) => t.value === value)?.label ?? value;
  return (
    <>
      <Loading has error={error} onRetry={reload} />
      <Section title="화면 테마" badge={<Badge kind="on">{nameOf(data.theme)}</Badge>} desc="데스크톱 앱에서는 대시보드 탭과 맨 위 줄도 같은 테마로 보여요." save={theme} also="다크 라이트 자동 색">
        <div className="pick-grid three" role="radiogroup" aria-label="화면 테마">
          {[...data.themes].sort((a, b) => themeOrder.indexOf(a.value) - themeOrder.indexOf(b.value)).map((t) => (
            <label key={t.value} className="pick theme-pick" title={t.label}>
              <input type="radio" className="sr-only" name="theme" value={t.value} checked={data.theme === t.value} onChange={() => pickTheme(t.value)} />
              <span className={`thumb ${thumbs[t.value] ?? "dark"}`} aria-hidden="true"><span><i /><i /><i /></span><span><i /><i /><i /></span></span>
              <span className="pick-foot"><b>{nameOf(t.value)}</b>{data.theme === t.value && <span className="badge on" aria-hidden="true">사용 중</span>}</span>
            </label>
          ))}
        </div>
      </Section>
      <Section title="데스크톱 알림" desc="Windows 알림 센터에 어디까지 보일지 정해요." save={notify}>
        <SwitchRow title="알림에 답 앞부분 보이기" badge={<Badge kind="warn">회사에서는 끄기</Badge>} sub="'답 끝' · '실패' 알림에 답 앞 80자가 보이고 알림 센터에 남아요. 승인 · 질문 알림은 늘 방 제목만 보여요."
          name="notifyBody" checked={data.notifyBody} onChange={(on) => void saveShown(notify, setData, { notifyBody: !on }, { notifyBody: on }, "Notify", { notifyBody: String(on) })} />
      </Section>
      <Section title="긴 대화" desc="대화가 길어지면 앞 내용을 요약해 이어 가요." warn={!!data.idleCompactError} save={compact} also="압축 컨텍스트 요약 compact">
        <SwitchRow title="쉬는 동안 미리 요약하기" sub="Claude 방의 대화가 15만 토큰을 넘으면, 답이 끝나고 1분 동안 새 말이 없을 때 미리 요약해요. 답하는 도중에 멈추는 일이 줄어요."
          checked={data.idleCompact} disabled={!!data.idleCompactError} onChange={(on) => void saveShown(compact, setData, { idleCompact: !on }, { idleCompact: on }, "IdleCompact", { on: String(on) })} />
        {data.idleCompactError && <Warn>idle-compact.json을 읽지 못해 미리 요약하지 않아요 (덮어쓰지 않음): {data.idleCompactError}</Warn>}
      </Section>
      <Profiles data={data} setData={setData} reload={reload} />
      <SnippetList data={data} setData={setData} reload={reload} />
    </>
  );
}

interface PartProps { data: GeneralJson; setData: SetData<GeneralJson>; reload: () => void }

function Profiles({ data, setData, reload }: PartProps) {
  const save = useSave(reload);
  return (
    <Section title="프로필" badge={<Badge>{data.profiles.length}개</Badge>} desc="말풍선 · 방 목록 · 미니 창에 보일 이름 · 색 · 그림이에요. 비우면 기본값을 써요." warn={!!data.profilesError} save={save} also="아바타 캐릭터">
      <More>그림은 png · jpg · webp, {data.maxImageKb}KB까지이고 고르면 바로 바뀌어요 (회사 모드에서는 숨겨요). 외부 에이전트는 호출 기록에 나온 이름, 서브에이전트는 종류(기본 종류 · 작업 폴더 .claude/agents)로 나와요.</More>
      {data.profilesError && <Warn>profiles.json을 읽지 못해 저장을 막았어요 (덮어쓰지 않음): {data.profilesError}</Warn>}
      <ul className="profile-grid">
        {data.profiles.map((p) => (
          <Profile key={p.key} p={p} max={data.maxProfileName} busy={save.busy}
            onSave={(name, color, extra) => save.run("Profile", Promise.resolve(extra).then((more) => ({ key: p.key, name, color, ...more }))).then((ok) => {
              if (ok) setData((d) => d && { ...d, profiles: d.profiles.map((x) => (x.key === p.key ? { ...x, name: name.trim() || null, color: color.trim() || null } : x)) });
              return ok;
            })} />
        ))}
      </ul>
    </Section>
  );
}

/** 색을 정하지 않은 아바타의 바탕 (chat.css의 .avatar). */
const defaultColor = "#b5532f";
const isColor = (text: string) => /^#[0-9a-f]{6}$/i.test(text);

type Extra = Record<string, string | File>;

function Profile({ p, max, busy, onSave }: { p: ProfileRowJson; max: number; busy: boolean; onSave: (name: string, color: string, extra?: Extra | Promise<Extra>) => Promise<boolean> }) {
  // 쓰는 중인 값 — null이면 저장한 값 그대로
  const [name, setName] = useState<string | null>(null);
  const [color, setColor] = useState<string | null>(null);
  const savedName = p.name ?? "";
  const savedColor = p.color ?? "";
  const hex = (color ?? savedColor).trim();
  // 색 고르기 칸은 #rrggbb만 받는다 — 글로 쓰다 만 동안에는 저장한 색에 머물고, 글은 그대로 둔다
  const swatch = isColor(hex) ? hex : hex === "" ? defaultColor : p.color ?? defaultColor;
  const dirty = (name ?? savedName) !== savedName || (color ?? savedColor) !== savedColor;
  const saveText = async () => { 
    if (!await onSave(name ?? savedName, color ?? savedColor)) return;
    setName((now) => (now === name ? null : now)); // 저장하는 동안 이어 쓴 것은 남긴다
    setColor((now) => (now === color ? null : now));
  };
  return (
    <li data-profile={p.key}>
      <form onSubmit={(e) => { e.preventDefault(); void saveText(); }}>
        <span className="avatar" style={{ background: swatch }}>{p.imageUrl && <img src={p.imageUrl} alt="" />}<span className="avatar-letter">{p.letter}</span></span>
        <span className="who-key">{p.label}</span>
        <input className="field who-name" name="name" aria-label={`${p.label} 보이는 이름`} placeholder={p.defaultName} maxLength={max} value={name ?? savedName} onChange={(e) => setName(e.target.value)} />
        <span className="who-color">
          <input type="color" className="swatch" aria-label={`${p.label} 색 고르기`} title={hex === "" ? "기본 색 — 눌러서 골라요" : "색 고르기"} value={swatch} onChange={(e) => setColor(e.target.value)} />
          <input className="field mono color" name="color" aria-label={`${p.label} 색`} placeholder="기본 색" title="#rrggbb 모양 (예: #c26b3a). 비우면 기본 색" pattern="\s*#[0-9A-Fa-f]{6}\s*" aria-invalid={hex !== "" && !isColor(hex)} maxLength={7} value={color ?? savedColor} onChange={(e) => setColor(e.target.value)} />
        </span>
        {/* 그림만 바꿀 때 쓰다 만 이름 · 색이 같이 저장되지 않게 저장한 값을 보낸다 */}
        <label className="btn file-btn">그림<input type="file" name="image" className="sr-only" aria-label={`${p.label} 그림`} accept="image/png,image/jpeg,image/webp" disabled={busy} onChange={(e) => {
          const file = e.target.files?.[0];
          e.target.value = "";
          if (file) void onSave(savedName, savedColor, avatarFile(file).then((image) => ({ image })));
        }} /></label>
        {p.imageUrl && <button type="button" className="btn" disabled={busy} onClick={() => void onSave(savedName, savedColor, { clearImage: "true" })}>그림 지우기</button>}
        {dirty && <button type="submit" className="btn primary" disabled={busy}>저장</button>}
      </form>
    </li>
  );
}

function SnippetList({ data, setData, reload }: PartProps) {
  const save = useSave(reload);
  return (
    <Section title="지시 상용구" badge={<Badge>{data.snippets.length}/{data.maxSnippets}개</Badge>} desc={<>방 입력칸에 <code>;이름</code>을 치면 목록이 뜨고, 고르면 글이 입력칸에 들어가요 (보내지 않음).</>} save={save}>
      <More>이름은 {data.maxSnippetName}자, 글은 {data.maxSnippetText}자, 모두 {data.maxSnippets}개까지예요.</More>
      <ul className="set-rows">
        {data.snippets.map((s) => (
          <Snippet key={s.name} s={s} data={data} busy={save.busy}
            onSave={async (next) => {
              const ok = await save.run("SnippetSave", { original: s.name, name: next.name, text: next.text });
              if (ok) setData((d) => d && { ...d, snippets: d.snippets.map((x) => (x.name === s.name ? { name: next.name.trim(), text: next.text } : x)) });
              return ok;
            }}
            onRemove={() => { if (confirm(`상용구 "${s.name}"을 지울까요?`)) void save.run("SnippetRemove", { original: s.name }); }} />
        ))}
      </ul>
      <AddForm save={save} handler="SnippetSave">
        <input className="field" name="name" aria-label="새 상용구 이름" placeholder="이름 (예: 리뷰)" maxLength={data.maxSnippetName} required />
        <textarea className="field grow" name="text" aria-label="새 상용구 글" rows={2} placeholder="넣을 글 (예: /self-review sub)" maxLength={data.maxSnippetText} required />
      </AddForm>
    </Section>
  );
}

function Snippet({ s, data, busy, onSave, onRemove }: { s: SnippetJson; data: GeneralJson; busy: boolean; onSave: (next: SnippetJson) => Promise<boolean>; onRemove: () => void }) {
  const [draft, setDraft] = useState<SnippetJson | null>(null);
  const [sending, setSending] = useState(false); // 이름이 바뀌면 줄이 새로 서므로, 보내는 동안은 이어 쓰지 못하게
  const now = draft ?? s;
  const dirty = now.name !== s.name || now.text !== s.text;
  return (
    <li data-snippet={s.name}>
      <form onSubmit={(e) => { e.preventDefault(); setSending(true); void onSave(now).then((ok) => { setSending(false); if (ok) setDraft(null); }); }}>
        <input className="field" name="name" aria-label="상용구 이름" maxLength={data.maxSnippetName} readOnly={sending} value={now.name} onChange={(e) => setDraft({ ...now, name: e.target.value })} />
        <textarea className="field grow" name="text" aria-label={`${s.name} 글`} rows={2} maxLength={data.maxSnippetText} readOnly={sending} value={now.text} onChange={(e) => setDraft({ ...now, text: e.target.value })} />
        {dirty && <button type="submit" className="btn primary" disabled={busy}>저장</button>}
        <button type="button" className="btn" disabled={busy} onClick={onRemove}>지우기</button>
      </form>
    </li>
  );
}
