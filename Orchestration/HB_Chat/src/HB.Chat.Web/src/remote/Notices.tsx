import { useEffect, useState } from "react";
import { errorText, getJson, postJson } from "../shared/api";
import { Icon } from "../shared/Icons";
import { Menu } from "../shared/Menu";
import { deviceName } from "./Gate";

/** key = 알림을 신청할 때 넣는 PC의 공개 열쇠. on · ends = PC가 이 브라우저에 보내는지 · 답이 끝난 것도 보내는지. */
interface State { key: string; on: boolean; ends: boolean }

const can = "serviceWorker" in navigator && "PushManager" in window && "Notification" in window;

/** 알림을 누르면 서비스 워커(sw.js)가 갈 방을 보낸다. 지문 화면이면 주소만 바뀌어 있다가 들어온 뒤 그 방이 열린다. */
export function followNotices() {
  if (can) navigator.serviceWorker.onmessage = ({ data }) => {
    if (typeof data !== "string" || data === location.pathname) return;
    history.pushState(null, "", data);
    dispatchEvent(new PopStateEvent("popstate"));
  };
}

/** 이 브라우저의 알림 켜기 · 받을 것 고르기 · 끄기. */
export function Notices() {
  const [state, setState] = useState<State | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const load = async () => {
    const now = await getJson<State>("/push");
    setState({ ...now, on: now.on && Notification.permission === "granted" && !!(await subscription()) }); // 폰에서 알림을 막았으면 꺼진 것이다
  };
  useEffect(() => { if (can) load().catch((e: unknown) => setError(why(e))); }, []);
  const run = async (work: () => Promise<unknown>) => {
    setBusy(true);
    setError(null);
    try { await work(); } catch (e) { setError(why(e)); }
    await load().catch(() => {}); // 못 켰어도 지금 상태를 보인다
    setBusy(false);
  };
  if (!can || !(state || error)) return null;
  return (
    <>
      {!state?.on ? <button type="button" className="btn" disabled={busy} onClick={() => void run(turnOn)}><Icon name="bell" size={14} />{busy ? "켜는 중…" : "알림 켜기"}</button> : (
        <Menu label={<><Icon name="bell" size={14} />{state.ends ? "알림 켬" : "알림: 승인 · 질문만"}</>} title="알림" up>
          <button type="button" disabled={busy} onClick={() => void run(() => choose(!state.ends))}>{state.ends ? "승인 · 질문만 받기" : "답이 끝난 것도 받기"}</button>
          <button type="button" disabled={busy} onClick={() => void run(turnOff)}>알림 끄기</button>
        </Menu>
      )}
      {error && <p className="error-line" role="alert">{error}</p>}
    </>
  );
}

const subscription = async () => (await navigator.serviceWorker.getRegistration())?.pushManager.getSubscription();

async function turnOn() {
  if (await Notification.requestPermission() !== "granted") throw new Error("이 브라우저가 알림을 막고 있어요. 브라우저의 사이트 설정에서 알림을 허용한 뒤 다시 눌러 주세요.");
  const { key } = await getJson<State>("/push");
  await navigator.serviceWorker.register("/sw.js");
  const { pushManager } = await navigator.serviceWorker.ready;
  await (await pushManager.getSubscription())?.unsubscribe(); // 앞 신청은 다른 열쇠에 묶였을 수 있다
  const { endpoint } = await pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: key });
  await postJson("/push/on", { address: endpoint, ends: true, name: await deviceName() });
  await postJson("/push/check"); // "알림을 켰어요"가 온다
}

async function choose(ends: boolean) {
  await postJson("/push/on", { address: (await subscription())?.endpoint, ends, name: await deviceName(), change: true });
}

async function turnOff() {
  await postJson("/push/off");
  await (await subscription())?.unsubscribe();
}

const why = (e: unknown) => (e instanceof DOMException ? `브라우저가 알림을 켜지 못했어요 — ${e.message}` : e instanceof TypeError ? errorText(e) : e instanceof Error ? e.message : String(e));
