import { useCallback, useEffect, useRef, useState, type FormEvent, type ReactNode } from "react";
import { getJson, HttpError, loginNeeded } from "../shared/api";

/** 폰 입구로 연 화면인가 — 서버가 첫 문서에 표시한다. PC에서 연 화면에는 로그인이 없다. */
export const phone = "remote" in document.documentElement.dataset;

/** until = 들어온 것이 끝나는 때 (이 기기 시계, 0이면 안 들어옴). */
interface Entry { until: number; hasDevices: boolean }

/** 지문으로 들어온 동안만 안을 보인다. 로그인이 끝나면(시간이 다 됨 · PC에서 끊음) 다시 지문 화면이 된다. */
export function Gate({ children }: { children: ReactNode }) {
  const [entry, setEntry] = useState<Entry | null>(null);
  const [error, setError] = useState<string | null>(null);
  const asked = useRef(0);
  const check = useCallback(async () => {
    const mine = ++asked.current; // 겹쳐 물으면 마지막 답만 쓴다 — 늦게 온 앞 답이 방금 들어온 것을 덮지 않게
    try {
      const { leftMs, hasDevices } = await getJson<{ leftMs: number; hasDevices: boolean }>("/remote/state");
      if (mine !== asked.current) return;
      setEntry({ until: leftMs > 0 ? Date.now() + leftMs : 0, hasDevices });
      setError(null);
    } catch (e) {
      if (mine === asked.current) setError(why(e)); // 들어와 있으면 그대로 둔다 — 망이 끊긴 것은 안쪽 화면이 알린다
    }
  }, []);
  useEffect(() => {
    void check();
    const again = () => void check();
    addEventListener(loginNeeded, again);
    return () => removeEventListener(loginNeeded, again);
  }, [check]);
  const until = entry?.until ?? 0;
  // PC에 닿지 않아도 시간이 다 되면 닫는다. 폰이 자는 동안에는 타이머가 멈추므로 다시 켤 때 시계로 본다
  useEffect(() => {
    if (!until) return;
    const close = () => setEntry((e) => e && { ...e, until: 0 });
    const look = () => { if (Date.now() >= until) close(); };
    const timer = setTimeout(close, until - Date.now());
    document.addEventListener("visibilitychange", look);
    return () => { clearTimeout(timer); document.removeEventListener("visibilitychange", look); };
  }, [until]);
  if (until) return children;
  return (
    <main className="gate">
      <h1>HB Chat</h1>
      {error ? <><p className="error-line" role="alert">{error}</p><button type="button" className="btn" onClick={() => void check()}>다시</button></>
        : entry ? <Enter hasDevices={entry.hasDevices} onIn={check} />
          : <p className="muted">여는 중…</p>}
    </main>
  );
}

function Enter({ hasDevices, onIn }: { hasDevices: boolean; onIn: () => Promise<void> }) {
  const [code, setCode] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const run = async (work: () => Promise<void>) => {
    setBusy(true);
    setError(null);
    try {
      await work();
      await onIn();
    } catch (e) {
      setError(why(e));
    }
    setBusy(false);
  };
  const submit = (e: FormEvent) => { e.preventDefault(); void run(() => register(code)); };
  if (!("PublicKeyCredential" in window && "parseCreationOptionsFromJSON" in PublicKeyCredential))
    return <p className="warn-text">이 브라우저에서는 지문을 쓸 수 없어요. 새 Chrome으로 열어 주세요.</p>;
  return (
    <>
      {hasDevices && <button type="button" className="btn primary" disabled={busy} onClick={() => void run(logIn)}>지문으로 들어가기</button>}
      <form onSubmit={submit}>
        <label htmlFor="gate-code">{hasDevices ? "처음 쓰는 기기면 번호로 등록해요." : "이 기기를 먼저 등록해 주세요."}</label>
        <p className="muted note">번호는 PC의 설정 → 연결 맨 위에서 만들어요.</p>
        <div className="gate-row">
          <input id="gate-code" className="field" inputMode="numeric" autoComplete="off" placeholder="1234 5678" maxLength={12} required value={code} onChange={(e) => setCode(e.target.value)} />
          <button type="submit" className={hasDevices ? "btn" : "btn primary"} disabled={busy}>등록</button>
        </div>
      </form>
      {busy ? <p className="muted" role="status">지문을 기다리는 중…</p> : error && <p className="error-line" role="alert">{error}</p>}
      <p className="muted note">얼굴이나 화면 잠금 번호로도 돼요. 한 번 들어오면 12시간 동안 다시 묻지 않아요.</p>
    </>
  );
}

interface Asked<T> { id: string; options: T }

async function register(code: string) {
  const name = await deviceName();
  const { id, options } = await send<Asked<PublicKeyCredentialCreationOptionsJSON>>("register", { code });
  let made: Credential | null;
  try {
    made = await navigator.credentials.create({ publicKey: PublicKeyCredential.parseCreationOptionsFromJSON(options) });
  } catch (e) {
    throw e instanceof DOMException && e.name === "InvalidStateError" ? new Error("이 기기에서 쓸 수 있는 열쇠가 이미 등록돼 있어요 (같은 구글 계정의 다른 기기에서 등록한 것일 수도 있어요). \"지문으로 들어가기\"를 눌러 주세요.") : e;
  }
  await send("register/finish", { id, credential: JSON.stringify(made), name });
}

async function logIn() {
  const { id, options } = await send<Asked<PublicKeyCredentialRequestOptionsJSON>>("login", {});
  let got: Credential | null;
  try {
    got = await navigator.credentials.get({ publicKey: PublicKeyCredential.parseRequestOptionsFromJSON(options) });
  } catch (e) {
    throw canceled(e) ? new Error("지문을 확인하지 못했어요. 다시 눌러 주세요. PC에서 끊은 기기면 번호로 다시 등록해야 해요.") : e;
  }
  await send("login/finish", { id, credential: JSON.stringify(got) });
}

async function send<T>(what: string, body: object): Promise<T> {
  const res = await fetch(`/remote/${what}`, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
  if (!res.ok) throw new HttpError(res.status, await res.text());
  return (res.status === 204 ? null : await res.json()) as T;
}

/** 지문 창을 닫음 · 시간이 지남 · 맞는 열쇠가 없음 — 브라우저는 셋을 가려 주지 않는다. */
const canceled = (e: unknown) => e instanceof DOMException && e.name === "NotAllowedError";

const why = (e: unknown) =>
  e instanceof TypeError ? "PC에 닿지 못했어요. PC가 켜져 있는지, 이 기기와 PC의 Tailscale이 켜져 있는지 봐 주세요."
    : canceled(e) ? "지문을 확인하지 못했어요. 다시 해 주세요."
      : e instanceof Error ? e.message : String(e);

/** PC의 기기 목록에 보일 이름 (폰 모델, 모르면 운영체제). PC에서 바꿀 수 있다. */
async function deviceName(): Promise<string> {
  const { userAgentData: agent } = navigator as { userAgentData?: { platform: string; getHighEntropyValues(hints: string[]): Promise<{ model?: string }> } };
  return agent ? (await agent.getHighEntropyValues(["model"])).model || agent.platform : "";
}
