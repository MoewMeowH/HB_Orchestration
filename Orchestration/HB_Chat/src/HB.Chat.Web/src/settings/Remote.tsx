import { useContext, useEffect, useState } from "react";
import type { RemoteDeviceJson, RemoteJson, RemotePlanJson } from "../api-types";
import { errorText, getJson } from "../shared/api";
import { clock, shortTime } from "../shared/format";
import { More } from "../shared/rules";
import { Badge, Loading, Saved, Section, useSave, Warn, type Save, type TabProps } from "./parts";

/** 폰(다른 PC)의 등록 번호 · 등록한 기기. 폰에서는 설정이 막혀 있어 이 PC에서만 본다. */
export function Remote({ active, data, error, reload }: TabProps & { data: RemoteJson | null; error: string | null; reload: () => void }) {
  const save = useSave(reload);
  const link = useSave(reload);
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
    <Section id="phone" title="폰에서 쓰기" badge={data.needsRestart ? <Badge kind="on">다시 켜기 필요</Badge> : data.address ? <Badge kind="ok">입구 열림</Badge> : data.closed ? <Badge kind="warn">열지 못함</Badge> : <Badge>꺼짐</Badge>} warn={!!data.closed || !!data.loadError} save={save} also="휴대폰 모바일 핸드폰 원격 PC 이름 아이콘"
      action={data.address && <button type="button" className="btn" disabled={save.busy || !!data.loadError} onClick={() => void save.run("RemoteCode")}>{code ? "번호 새로 만들기" : "등록 번호 만들기"}</button>}>
      <Loading has error={error} onRetry={reload} />
      {data.address ? <p className="muted note">폰(다른 PC)의 Chrome에서 <span className="mono">{data.address}</span>을 열고, 여기서 만든 번호를 넣으면 등록돼요. 그 뒤로는 지문으로 들어와요.</p>
        : data.closed ? <Warn>폰 입구를 열지 못했어요 — {data.closed}{data.linked && " · Tailscale은 아직 이 PC의 그 포트로 이어져 있어요. 쓰지 않을 거면 연동을 끄세요."}</Warn>
          : !data.needsRestart && <p className="muted note">이 PC와 폰에 Tailscale을 깔고 같은 계정으로 로그인했으면, 여기서 바로 켤 수 있어요.</p>}
      {data.needsRestart && <p className="callout" role="status">{data.linked ? "연동해 뒀어요. 앱을 껐다 켜면 폰 입구가 열려요." : "폰 입구를 닫았어요. 다시 연동하려면 앱을 껐다 켜 주세요."}</p>}
      {!data.byHand && !data.linked && !data.needsRestart && !data.closed && <LinkUp save={link} />}
      {data.loadError && <Warn>remote-devices.json을 읽지 못해 아무 기기도 들어올 수 없어요 (덮어쓰지 않음): {data.loadError}</Warn>}
      {data.address && (
        <>
          <More>한 번 들어오면 12시간 동안 지문을 다시 묻지 않아요. 폰을 잃어버렸으면 여기서 끊으세요 — 열려 있던 화면도 바로 닫혀요.</More>
          {code && <div className="pair-box" role="status"><p className="pair-code">{code.slice(0, 4)} {code.slice(4)}</p><p className="muted note">{clock(data.codeUntil!)}까지, 한 번만 쓸 수 있어요.</p></div>}
          <PcName data={data} save={save} />
          {data.devices.length > 0 && (
            <ul className="set-rows">
              {data.devices.map((d) => <Device key={d.id} d={d} max={data.maxName} busy={save.busy} onRename={(name) => save.run("RemoteRename", { id: d.id, name })} onPushOff={(id) => void save.run("RemotePushOff", { id })}
                onRemove={() => { if (confirm(`"${d.name}"을(를) 끊을까요?\n바로 들어오지 못하게 되고, 다시 쓰려면 번호로 새로 등록해야 해요.`)) void save.run("RemoteRemove", { id: d.id }); }} />)}
            </ul>
          )}
        </>
      )}
      {data.linked && <p><button type="button" className="btn danger" disabled={link.busy} onClick={() => {
        if (confirm("폰 연동을 끌까요?\n폰에서 바로 못 들어오게 되고, 열려 있던 화면도 끊겨요. 등록한 기기 목록은 남아요.")) void link.run("RemoteUnlink");
      }}>연동 끄기</button></p>}
      {data.byHand && <More>설정(appsettings.local.json이나 실행 인자)의 Chat:Remote를 쓰고 있어 여기서는 연동하거나 끌 수 없어요. 끄려면 그것을 지우고 <code>tailscale serve --https=443 --set-path=/ off</code>를 돌린 뒤 앱을 다시 켜요.</More>}
      <Said save={link} off={data.linked} />
    </Section>
  );
}

const Said = ({ save, off }: { save: Save; off: boolean }) => save.busy ? <p className="muted note" role="status">{off ? "연동을 끄는 중…" : "Tailscale에 거는 중… (길면 1~2분)"}</p>
  : save.note && <p className={save.note.ok ? "ok note" : "error-line"} role={save.note.ok ? "status" : "alert"}>{save.note.text}</p>;

/** 누른 단추가 사라지므로 초점을 새로 나온 것으로 옮긴다. */
const focusIt = (el: HTMLElement | null) => el?.focus();

/** 폰 연동 하기: 이 PC의 Tailscale을 읽어 할 일을 먼저 보이고, 확인하면 한다. */
function LinkUp({ save }: { save: Save }) {
  const [plan, setPlan] = useState<RemotePlanJson | null>(null);
  const [looking, setLooking] = useState(false);
  const look = async () => {
    save.clear(); // 앞서 한 결과가 새로 보일 것과 섞이지 않게
    setLooking(true);
    try { setPlan(await getJson<RemotePlanJson>("/Settings?handler=RemotePlanJson")); }
    catch (e) { setPlan({ why: errorText(e), port: 0, serve: false, devices: 0 }); }
    setLooking(false);
  };
  if (!plan?.address) return (
    <>
      <p><button type="button" className="btn primary" disabled={looking || save.busy} onClick={() => void look()}>{looking ? "Tailscale을 보는 중…" : "폰 연동 하기"}</button></p>
      {plan?.why && !looking && <p className="error-line" role="alert">{plan.why}</p>}
    </>
  );
  return (
    <div className="link-plan" role="group" aria-label="폰 연동 확인" tabIndex={-1} ref={focusIt}>
      <dl>
        <dt>폰에서 열 주소</dt><dd className="mono wrap">{plan.address}</dd>
        <dt>들어올 수 있는 계정</dt><dd className="wrap">{plan.login}</dd>
      </dl>
      <p className="note">누르면 이 주소와 계정을 저장하고, {plan.serve ? <>이 주소를 이 앱(포트 {plan.port})에 이어요 — <code>tailscale serve</code></> : "이미 이어져 있는 tailscale serve를 그대로 써요"}. 내 Tailscale 안에서만 열리고 인터넷에는 공개하지 않아요. PC를 다시 켜도 남아요.</p>
      {plan.devices > 0 && <Warn>전에 등록한 기기 {plan.devices}대는 주소가 그때와 다르면 다시 등록해야 해요.</Warn>}
      <p className="add-form">
        <button type="button" className="btn primary" disabled={save.busy} onClick={() => void save.run("RemoteLink", { address: plan.address!, login: plan.login! }).then((ok) => { if (!ok) setPlan(null); })}>연동하기</button>
        <button type="button" className="btn" disabled={save.busy} onClick={() => setPlan(null)}>그만두기</button>
      </p>
    </div>
  );
}

/** 이 PC의 이름 — 한 폰에 PC를 여럿 이어도 갈리게. */
function PcName({ data, save }: { data: RemoteJson; save: Save }) {
  const [draft, setDraft] = useState<string | null>(null);
  const now = draft ?? data.pcName;
  return (
    <form className="add-form" onSubmit={(e) => { e.preventDefault(); if (now !== data.pcName) void save.run("RemotePcName", { name: now }).then((ok) => { if (ok) setDraft((x) => (x === draft ? null : x)); }); }}>
      <label className="note" htmlFor="pc-name">이 PC의 이름</label>
      <input id="pc-name" className="field" size={16} maxLength={data.maxPcName} placeholder={data.defaultPcName} value={now} onChange={(e) => setDraft(e.target.value)} />
      {now !== data.pcName && <button type="submit" className="btn primary" disabled={save.busy}>바꾸기</button>}
      <span className="muted note">폰의 앱 아이콘 · 알림 · 화면에 보여요. 비우면 Tailscale의 PC 이름이에요.</span>
    </form>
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
