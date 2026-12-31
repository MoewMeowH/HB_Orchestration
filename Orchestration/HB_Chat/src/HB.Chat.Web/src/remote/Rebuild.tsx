import { useEffect, useState } from "react";
import type { RebuildJson, RebuildStopsJson } from "../api-types";
import { errorText, getJson, postPage } from "../shared/api";
import { Icon } from "../shared/Icons";

/** 폰에서 PC의 앱을 다시 빌드하고 켠다. 결과는 새로 켜진 서버가 주고, 확인을 누르면 새로 빌드한 화면으로 다시 연다. */
export function Rebuild({ started, result }: RebuildJson) {
  const [asking, setAsking] = useState<RebuildStopsJson | null>(null); // 한 번 더 누르기를 기다린다
  const [askedOf, setAskedOf] = useState<string | null>(null); // 부탁을 받은 서버가 켜진 때 — 다른 서버가 되면 다시 켜진 것이다
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  useEffect(() => { if (result) setAskedOf(null); }, [result]); // 다시 켜지 못하면 같은 서버에 결과가 온다
  const run = async (work: () => Promise<void>) => {
    setBusy(true);
    setError(null);
    try { await work(); } catch (e) { setError(errorText(e)); }
    setBusy(false);
  };
  const ask = () => run(async () => setAsking(await getJson<RebuildStopsJson>("/?handler=RebuildStopsJson")));
  const start = ({ counts }: RebuildStopsJson) => run(async () => {
    setAsking(null);
    await postPage("/", "Rebuild", { counts: counts.map(String) });
    setAskedOf(started);
  });
  const seen = () => run(async () => {
    await postPage("/", "RebuildSeen");
    location.reload();
  });
  if (askedOf === started) return <p className="rebuild" role="status">다시 빌드하는 중이에요. 몇 분 동안 연결이 끊겨요. 끝나면 여기에 알려요.</p>;
  return (
    <>
      {asking ? (
        <div className="rebuild">
          <p>PC에 받아 둔 코드로 다시 빌드하고 켤까요? 몇 분 동안 앱이 꺼져 있어요. 오케스트레이션 서버 · 모드 · 에이전트 설정도 옛 판이면 함께 맞춰요.</p>
          {asking.text && <p className="warn-text">지금 {asking.text}가 있어요. 앱을 끄면 멈춰요.</p>}
          <p className="pills">
            <button type="button" className="btn primary" disabled={busy} onClick={() => void start(asking)}>다시 빌드하고 켜기</button>
            <button type="button" className="btn" disabled={busy} onClick={() => setAsking(null)}>그만두기</button>
          </p>
        </div>
      ) : result && (
        <div className="rebuild" role="status">
          <p className={result.ok ? undefined : "warn-text"}>{result.title}</p>
          {result.text && <p className="muted wrap">{result.text}</p>}
          <button type="button" className="btn" disabled={busy} onClick={() => void seen()}>확인</button>
        </div>
      )}
      {!asking && <button type="button" className="btn" disabled={busy} title="다시 빌드하고 켜기" onClick={() => void ask()}><Icon name="reload" size={14} />다시 빌드</button>}
      {error && <p className="error-line" role="alert">{error}</p>}
    </>
  );
}
