import { useContext, useEffect, useState } from "react";
import type { RemoteDeviceJson, RemoteJson } from "../api-types";
import { clock, shortTime } from "../shared/format";
import { More } from "../shared/rules";
import { Badge, Loading, Saved, Section, useSave, Warn, type TabProps } from "./parts";

/** 폰(다른 PC)의 등록 번호 · 등록한 기기. 폰에서는 설정이 막혀 있어 이 PC에서만 본다. */
export function Remote({ active, data, error, reload }: TabProps & { data: RemoteJson | null; error: string | null; reload: () => void }) {
  const save = useSave(reload);
  const code = data?.code;
  // 번호가 떠 있는 동안: 폰이 등록을 마치거나 시간이 지나면 번호가 사라진다
  useEffect(() => {
    if (!active || !code) return;
    const timer = setInterval(reload, 2000);
    return () => clearInterval(timer);
  }, [active, code, reload]);
  const saved = useContext(Saved);
  const count = data?.devices.length;
  useEffect(() => { if (count !== undefined) saved(); }, [count, saved]); // 폰이 등록을 마치면 왼쪽 분류의 대수도
  if (!data) return <Section id="phone" title="폰에서 쓰기"><Loading error={error} onRetry={reload} /></Section>;
  return (
    <Section id="phone" title="폰에서 쓰기" badge={data.address ? <Badge kind="ok">입구 열림</Badge> : data.closed ? <Badge kind="warn">열지 못함</Badge> : <Badge>꺼짐</Badge>} warn={!!data.closed || !!data.loadError} save={save} also="휴대폰 모바일 핸드폰 원격"
      action={data.address && <button type="button" className="btn" disabled={save.busy || !!data.loadError} onClick={() => void save.run("RemoteCode")}>{code ? "번호 새로 만들기" : "등록 번호 만들기"}</button>}>
      <Loading has error={error} onRetry={reload} />
      {data.address ? <p className="muted note">폰(다른 PC)의 Chrome에서 <span className="mono">{data.address}</span>을 열고, 여기서 만든 번호를 넣으면 등록돼요. 그 뒤로는 지문으로 들어와요.</p>
        : data.closed ? <Warn>폰 입구를 열지 못했어요 — {data.closed}</Warn>
          : <p className="muted note">폰 입구를 켜지 않았어요. 켜는 방법은 README의 "폰에서 쓰기"에 있어요.</p>}
      {data.loadError && <Warn>remote-devices.json을 읽지 못해 아무 기기도 들어올 수 없어요 (덮어쓰지 않음): {data.loadError}</Warn>}
      {data.address && (
        <>
          <More>한 번 들어오면 12시간 동안 지문을 다시 묻지 않아요. 폰을 잃어버렸으면 여기서 끊으세요 — 열려 있던 화면도 바로 닫혀요.</More>
          {code && <div className="pair-box" role="status"><p className="pair-code">{code.slice(0, 4)} {code.slice(4)}</p><p className="muted note">{clock(data.codeUntil!)}까지, 한 번만 쓸 수 있어요.</p></div>}
          {data.devices.length > 0 && (
            <ul className="set-rows">
              {data.devices.map((d) => <Device key={d.id} d={d} max={data.maxName} busy={save.busy} onRename={(name) => save.run("RemoteRename", { id: d.id, name })} onPushOff={(id) => void save.run("RemotePushOff", { id })}
                onRemove={() => { if (confirm(`"${d.name}"을(를) 끊을까요?\n바로 들어오지 못하게 되고, 다시 쓰려면 번호로 새로 등록해야 해요.`)) void save.run("RemoteRemove", { id: d.id }); }} />)}
            </ul>
          )}
        </>
      )}
    </Section>
  );
}

function Device({ d, max, busy, onRename, onPushOff, onRemove }: { d: RemoteDeviceJson; max: number; busy: boolean; onRename: (name: string) => Promise<boolean>; onPushOff: (id: string) => void; onRemove: () => void }) {
  const [draft, setDraft] = useState<string | null>(null);
  const now = draft ?? d.name;
  return (
    <li data-device={d.id}>
      <form onSubmit={(e) => { e.preventDefault(); void onRename(now).then((ok) => { if (ok) setDraft((x) => (x === draft ? null : x)); }); }}>
        <input className="field grow" name="name" aria-label={`${d.name} 이름`} maxLength={max} required value={now} onChange={(e) => setDraft(e.target.value)} />
        {now !== d.name && <button type="submit" className="btn primary" disabled={busy}>바꾸기</button>}
        <span className="muted note">등록 {shortTime(d.createdAt)} · 마지막 {shortTime(d.lastLoginAt)}</span>
        {d.backedUp && <span className="badge" title="같은 구글 계정을 쓰는 다른 기기에서도 이 열쇠로 들어올 수 있어요">구글 계정에 저장됨</span>}
        <button type="button" className="btn danger" disabled={busy} onClick={onRemove}>끊기</button>
        {d.pushes.map((p) => (
          <div key={p.id} className="push-to">
            <span className="muted note">알림 켬 · {p.name} · {shortTime(p.since)}부터{p.ends ? "" : " · 승인 · 질문만"}</span>
            <button type="button" className="btn" aria-label={`${p.name} 알림 끄기`} disabled={busy} onClick={() => onPushOff(p.id)}>알림 끄기</button>
          </div>
        ))}
      </form>
    </li>
  );
}
