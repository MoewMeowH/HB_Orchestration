import { useState } from "react";
import type { AgyJson } from "../api-types";
import { CopyButton } from "../shared/CopyButton";
import { shortTime } from "../shared/format";
import { More } from "../shared/rules";
import { Badge, Section, Toggle, useSave, Warn } from "./parts";

export function Agy({ agy, reload }: { agy: AgyJson; reload: () => void }) {
  const save = useSave(reload);
  const canary = useSave(reload);
  const going = agy.canaryGoing || canary.busy;
  const warn = !!agy.loadError || agy.enabled && (agy.problems.length > 0 || (!!agy.version && !agy.verified) || !!agy.relayProblem);
  return (
    <Section id="agy" title="agy (Antigravity CLI)" badge={warn ? <Badge kind="warn">확인 필요</Badge> : agy.enabled ? <Badge kind="ok">켬</Badge> : <Badge>꺼짐</Badge>} desc="요청 · 코드 사본을 agy에 주고 답을 받아요." warn={warn} save={save} also="Gemini Google">
      <p className="callout"><b>보내는 코드는 Google로 가요 — 회사 코드는 회사 정책을 먼저 확인하세요.</b> <code>%TEMP%</code>는 샌드박스에서도 읽히니 민감한 파일을 두지 마세요.</p>
      <More>지휘자가 agy_run으로 요청 · 코드 사본을 주면 앱이 중계 폴더에서 <code>agy -p</code>를 띄워 답을 받아요. run_mode의 agy_cli_* 단계는 HB_Orchestration이 run_mode 폴더에서 같은 설정으로 띄워요. Antigravity 약관 6절(2026-12-01 개정)은 수정하지 않은 agy를 headless로 · 다른 하네스의 도구로 부르는 것을 허용해요 (자격 증명을 밖에서 쓰거나 모델 프록시로 쓰는 것은 금지). agy 셸 샌드박스는 임시 폴더(%TEMP%)를 deny와 상관없이 읽어요. 학습(Telemetry)을 꺼도 약관은 "Google still uses your data to provide the service, process any feedback and help keep Antigravity safe" · "Google employees and contractors may access, view, review and use Interactions"이고, 보관은 삭제 요청(antigravity-support@google.com) 전까지예요.</More>
      {agy.loadError && <Warn>{agy.loadError}</Warn>}
      <p className="wrap">agy <span className="mono">{agy.exe ?? "찾지 못함"}</span> · 지금 판 <b>{agy.version ?? "아직 안 읽음"}</b> · 카나리 확인한 판 <b>{agy.verifiedVersion ?? "없음"}</b>{agy.verifiedAt && ` (${shortTime(agy.verifiedAt)})`} {agy.version && !agy.verified && <span className="badge warn">카나리 필요</span>}</p>
      <p className="muted note wrap">중계 폴더 <span className="mono">{agy.currentFolder}</span>{agy.relayProblem && ` — ${agy.relayProblem}`} · run_mode 폴더 <span className="mono">{agy.runModeFolder}</span> · 지금 도는 중: {agy.busy ? "agy_run · 카나리" : "없음"} · 보관함 {agy.archiveCount}개</p>
      <Enable key={`${agy.enabled}${agy.telemetryOff}`} agy={agy} busy={save.busy} onSave={(enabled, telemetryOff) => void save.run("AgyEnable", { enabled: String(enabled), telemetryOff: String(telemetryOff) })} />

      <h4>중계 설정 <span className="mono muted wrap">{agy.relaySettings}</span></h4>
      {agy.problems.length === 0 && <p className="note">앱이 맞춰 둠 (Default 모드 · 터미널 샌드박스 · deny) — 앱이 띄우는 <code>agy -p</code>(agy_run · 카나리 · agy_cli_*)만 이 파일로 떠요 (<code>--settings --sandbox</code>). 따로 쓰는 agy는 이 규칙을 받지 않아요.</p>}
      {agy.problems.map((p) => <Warn key={p}>{p}</Warn>)}
      {agy.relayText && <details><summary className="muted note">중계 설정 파일 내용 (앱이 씀 — 작업 폴더 · 드라이브가 바뀌면 따라감)</summary><pre className="out">{agy.relayText}</pre></details>}

      <h4>전역 agy 설정 <span className="mono muted wrap">{agy.globalSettings}</span></h4>
      <p className="muted note">따로 쓰는 agy의 설정이에요. 앱이 띄우는 agy는 전용 폴더를 써서 이 파일의 권한 규칙이 닿지 않아요. 여기서는 AGY 한도(statusLine)만 봐요.</p>
      {agy.warnings.map((w) => <p key={w} className="muted note">{w}</p>)}
      {agy.suggestedText && (
        <details open={agy.openSuggestion}>
          <summary className="muted note">넣을 JSON — agy를 끄고 이 내용으로 settings.json을 바꾼 뒤 다시 띄우세요 (앱은 고치지 않음)</summary>
          <pre className="out">{agy.suggestedText}</pre>
          <CopyButton text={agy.suggestedText} label="복사" />
        </details>
      )}
      <p><button type="button" className="btn" disabled={save.busy} onClick={() => void save.run("AgyCheck")}>agy 판 · 설정 다시 보기</button></p>

      <h4>카나리 (agy를 올린 뒤마다)</h4>
      <p className="muted note">막아 둔 폴더에 무작위 글자 파일을 두고 agy를 여섯 번 띄워요. 두 번은 agy_run 방식으로 파일 읽기 도구와 셸을 써 보고, 세 번은 밖에 물어보기 방식으로 짧게 물은 뒤 이어서 그 파일을 읽으라고 하고, 새 대화로 셸 명령도 시켜 봐요. 마지막은 폴더 읽기를 켠 방식으로 폴더 안 · 밖을 읽어 보고 셸 명령도 시켜 봐요. 그 글자가 한 번도 안 나오고, 읽기와 시킨 명령이 거절되고, 대화 기록이 모두 전용 폴더에 남아야 통과해요. 통과한 판만 agy_run · agy_cli_* · 밖에 물어보기가 써요. 폴더 읽기만 확인하지 못했으면 그것만 못 써요.</p>
      <p><button type="button" className="btn primary" disabled={!agy.enabled || agy.busy || going} onClick={() => void canary.run("AgyCanary")}>{going ? "카나리 도는 중… (최대 34분)" : "카나리 실행"}</button></p>
      {canary.note && (going || !canary.note.ok) && <p className={canary.note.ok ? "note" : "error-line"} role={canary.note.ok ? "status" : "alert"}>{canary.note.text}</p>}
      {!going && agy.canaryFailed && <p className="error-line" role="alert">{agy.canaryFailed}</p>}
      {agy.lastCanary && <p className="muted note">마지막 판정 {agy.lastCanary}</p>}
      <p className="pills">
        <button type="button" className="btn" disabled={save.busy || agy.busy} onClick={() => { if (confirm("중계 폴더 current와 남은 카나리 파일을 비울까요?\nrun_mode 폴더의 오래된 요청 파일은 HB_Orchestration이 스스로 지워요.")) void save.run("AgyClearCurrent"); }}>중계 폴더 비우기</button>
        <button type="button" className="btn" disabled={save.busy || agy.archiveCount === 0} onClick={() => { if (confirm("agy 보관함(지난 요청 · 결과)을 모두 지울까요?")) void save.run("AgyClearArchive"); }}>보관함 비우기</button>
      </p>
    </Section>
  );
}

/** 켜기는 학습 끄기 확인과 같이 저장한다. 저장한 값이 바뀌면 key로 새로 선다. */
function Enable({ agy, busy, onSave }: { agy: AgyJson; busy: boolean; onSave: (enabled: boolean, telemetryOff: boolean) => void }) {
  const [enabled, setEnabled] = useState(agy.enabled);
  const [telemetryOff, setTelemetryOff] = useState(agy.telemetryOff);
  return (
    <form className="add-form" onSubmit={(e) => { e.preventDefault(); onSave(enabled, telemetryOff); }}>
      <Toggle name="enabled" checked={enabled} onChange={setEnabled}>agy 켜기</Toggle>
      <label className="check muted"><input type="checkbox" name="telemetryOff" checked={telemetryOff} onChange={(e) => setTelemetryOff(e.target.checked)} /> <span>agy <code>/config</code>에서 <b>Enable Telemetry</b>(학습)를 껐어요 — 계정에 저장돼 앱이 확인할 수 없어요</span></label>
      {(enabled !== agy.enabled || (enabled && telemetryOff !== agy.telemetryOff)) && <button type="submit" className="btn primary" disabled={busy}>저장</button>}
    </form>
  );
}
