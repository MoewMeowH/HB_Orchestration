import type { DecorJson } from "../api-types";
import { useJson } from "../shared/useRoomJson";
import { More } from "../shared/rules";
import { Badge, Loading, saveShown, Section, usePick, useSave, type TabProps } from "./parts";

export function Decor({ active }: TabProps) {
  const { data, error, setData, reload } = useJson<DecorJson>("/Settings?handler=DecorJson", active, 0);
  const pack = useSave(reload);
  const face = useSave(reload);
  const pickPack = usePick(pack, (value) => { if (data) void saveShown(pack, setData, { pack: data.pack }, { pack: value }, "StickerPack", { pack: value }); });
  if (!data) return <Loading error={error} onRetry={reload} />;
  const saveFaces = (faces: DecorJson["faces"]) => {
    void saveShown(face, setData, { faces: data.faces }, { faces }, "Faces", Object.fromEntries(faces.map((f) => [`face[${f.name}]`, f.tag ?? ""]))); // 서버가 통째로 바꾼다
  };
  const setFace = (name: string, tag: string) => saveFaces(data.faces.map((f) => (f.name === name ? { ...f, tag: tag || null } : f)));
  const mine = data.faces.filter((f) => f.tag).length;
  const now = data.packs.find((p) => p.value === data.pack);
  return (
    <>
      <Loading has error={error} onRetry={reload} />
      <Section title="스티커 팩" badge={now && <Badge kind="on">{now.label}</Badge>} desc="고르면 지휘자 표정 · 미니 창 · 말풍선 그림이 함께 바뀌어요. 방마다 다르게 하려면 방의 곁칸 → 방 정보에서 골라요." save={pack} also="캐릭터 테마">
        {data.packs.length === 0 ? <p className="muted note">팩 폴더가 없어요 — 기본 그림만 써요.</p> : (
          <div className="pick-grid packs" role="radiogroup" aria-label="전체 스티커 팩">
            {data.packs.map((p) => (
              <label key={p.value} className="pick pack-pick" title={p.label}>
                <input type="radio" className="sr-only" name="pack" value={p.value} checked={p.value === data.pack} onChange={() => pickPack(p.value)} />
                <span className="face-img">{p.url && <img src={p.url} alt="" loading="lazy" />}</span>
                <span className="grow"><b className="cut">{p.label}</b>{p.note && <span className="s-sub">{p.note}</span>}</span>
              </label>
            ))}
          </div>
        )}
        <More>스티커 폴더 아래 폴더 하나가 팩 하나예요. 안의 그림 이름은 기본과 같게 하고, 팩에 없는 그림은 기본 것으로 보여요. 팩 안의 faces 폴더에 얼굴 그림(idle.png 등)을 두면 방 머리 · 방 목록의 작은 얼굴로 써요. 폴더에 pack.json(<span className="mono">{'{"name": "보이는 이름"}'}</span>)을 두면 그 이름으로 보여요.</More>
      </Section>
      <Section title="지휘자 표정" badge={mine > 0 && <Badge>{mine}개 바꿈</Badge>} desc="상태마다 방 머리 · 방 목록 · 미니 창에 보일 그림이에요." save={face}
        action={mine > 0 && <button type="button" className="btn" disabled={face.busy} onClick={() => { if (confirm("표정을 모두 기본으로 되돌릴까요?")) saveFaces(data.faces.map((f) => ({ ...f, tag: null }))); }}>모두 기본으로</button>}>
        <ul className="face-grid">
          {data.faces.map((f) => (
            <li key={f.name} data-face={f.name}>
              <span className="face-img">{f.url && <img src={f.url} alt="" />}</span>
              <b>{f.label}</b>
              <select className="field" aria-label={`${f.label} 스티커`} value={f.tag ?? ""} onChange={(e) => setFace(f.name, e.target.value)}>
                <option value="">기본 ({f.defaultName})</option>
                {f.tag && !data.tags.includes(f.tag) && <option value={f.tag}>{f.tag} (지금 스티커 목록에 없음)</option>}
                {data.tags.map((t) => <option key={t} value={t}>{t}</option>)}
              </select>
            </li>
          ))}
        </ul>
        <More>괄호 안이 기본이에요 (설정 파일의 Chat:Expressions로 바꿀 수 있어요). 여기서 고른 것이 먼저예요.</More>
      </Section>
    </>
  );
}
