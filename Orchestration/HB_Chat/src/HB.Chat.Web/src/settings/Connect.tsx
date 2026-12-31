import { useEffect, useState } from "react";
import type { CliToolJson, ConnectJson, OutsideFolderJson, RemoteJson } from "../api-types";
import { shortTime } from "../shared/format";
import { More } from "../shared/rules";
import { useJson } from "../shared/useRoomJson";
import { Agy } from "./Agy";
import { Mcp } from "./Mcp";
import { Paths } from "./Paths";
import { Remote } from "./Remote";
import { Badge, Loading, saveShown, Section, Tiles, Toggle, useSave, Warn, type SetData, type TabProps } from "./parts";

export function Connect({ active }: TabProps) {
  const { data, error, setData, reload } = useJson<ConnectJson>("/Settings?handler=ConnectJson", active, 0);
  const phone = useJson<RemoteJson>("/Settings?handler=RemoteJson", active, 0);
  // 앞서 띄운 올리기 · 시험 · 카나리가 도는 중이면 끝날 때까지 몇 초마다 다시 본다
  const running = !!data && (data.toolsBusy || data.cli.running || data.agy.busy || data.agy.canaryGoing);
  useEffect(() => {
    if (!active || !running) return;
    const timer = setInterval(reload, 5000);
    return () => clearInterval(timer);
  }, [active, running, reload]);
  if (!data) return <Loading error={error} onRetry={reload} />;
  return (
    <>
      <Loading has error={error} onRetry={reload} />
      <Health data={data} phone={phone.data} phoneError={phone.error} />
      <CliTest data={data} reload={reload} />
      <Tools data={data} reload={reload} />
      <Mcp data={data} setData={setData} reload={reload} />
      <Remote active={active} data={phone.data} error={phone.error} reload={phone.reload} />
      <Codex data={data} setData={setData} reload={reload} />
      <Outside data={data} setData={setData} reload={reload} />
      <Paths data={data} reload={reload} />
      <Agy agy={data.agy} reload={reload} />
    </>
  );
}

/** 맨 위 네 칸: 무엇이 되고 무엇을 봐야 하는지. */
function Health({ data: { tools, cli, mcp, mcpError }, phone, phoneError }: { data: ConnectJson; phone: RemoteJson | null; phoneError: string | null }) {
  const missing = tools.filter((t) => !t.exe).map((t) => t.label);
  const old = tools.filter((t) => t.installed && t.latest && t.installed !== t.latest).length;
  const always = mcp.filter((m) => m.alwaysOn).length;
  const closed = phone && (phone.closed ?? phone.loadError);
  return (
    <Tiles label="연결 상태" tiles={[
      { to: "cli-tools", label: "CLI 도구", value: `${tools.length - missing.length} / ${tools.length}`, sub: missing.length ? `없음: ${missing.join(" · ")}` : old ? `올릴 것 ${old}개` : "모두 있어요", kind: missing.length ? undefined : "ok" },
      { to: "cli", label: "카드 자가 시험", value: cli.running ? "시험 중" : cli.needsCheck ? "확인 필요" : cli.checked ? "확인함" : "아직 안 함", sub: cli.needsCheck ? `지금 판 ${cli.seen ?? "모름"}` : cli.checked ? `판 ${cli.checked}` : "claude를 한 번 쓰면 판을 알아요", kind: cli.needsCheck ? "warn" : cli.checked ? "ok" : undefined },
      mcpError ? { to: "mcp", label: "MCP 서버", value: "확인 필요", sub: "목록을 못 읽었어요", kind: "warn" } : { to: "mcp", label: "MCP 서버", value: `${mcp.length}개`, sub: always ? `모든 방 기본 켬 ${always}개` : "방마다 켜요" },
      { to: "phone", label: "폰에서 쓰기", ...(closed ? { value: "확인 필요", sub: phone.closed ? "입구를 열지 못했어요" : "기기 목록을 못 읽었어요", kind: "warn" as const }
        : phone?.needsRestart ? { value: "다시 켜기 필요", sub: phone.linked ? "켜면 입구가 열려요" : "입구를 닫았어요", kind: "warn" as const }
        : phone ? phone.address ? { value: `${phone.devices.length}대 등록`, sub: "입구 열림", kind: "ok" as const } : { value: "꺼짐", sub: "입구를 켜지 않았어요" }
          : { value: "—", sub: phoneError ? "받지 못했어요" : "받는 중…" }) },
    ]} />
  );
}

function Tools({ data, reload }: { data: ConnectJson; reload: () => void }) {
  const save = useSave(reload);
  const [doing, setDoing] = useState<string | null>(null);
  const update = async (t: CliToolJson) => {
    // 설치는 공식 스크립트가 돈다 — 돌릴 명령을 먼저 보인다
    if (t.install && !confirm(`${t.label}를 설치할까요? 이 명령을 돌려요:\n\n${t.installText}`)) return;
    setDoing(t.name);
    await save.run("CliUpdate", { tool: t.name, install: String(t.install) });
    setDoing(null);
  };
  const check = async () => { setDoing("check"); await save.run("CliCheck"); setDoing(null); };
  const last = data.lastUpdate;
  const blocked = data.toolsBusy || save.busy;
  return (
    <Section id="cli-tools" title="CLI 도구" desc="이 앱이 쓰는 명령줄 도구예요. 올리기 · 설치는 도는 방이 없을 때만 돼요 (최대 5분)." save={save} also="업데이트 버전"
      action={<button type="button" className="btn" disabled={blocked} onClick={() => void check()}>{doing === "check" ? "확인 중…" : "버전 확인"}</button>}>
      <More>없는 도구는 공식 방법으로 설치해요. claude를 올리면 카드 자가 시험으로 확인하세요. agy는 백그라운드에서 스스로 올라가요 — 판이 바뀌면 agy 카드에서 카나리를 다시 돌려야 agy가 열려요.</More>
      <ul className="set-rows">
        {data.tools.map((t) => {
          const same = !!t.installed && t.installed === t.latest;
          return (
            <li key={t.name} data-tool={t.name}>
              <div className="grow">
                <b>{t.label}</b> {!t.exe ? <Badge>없음</Badge> : same ? <Badge kind="ok">최신</Badge> : t.installed && t.latest && <Badge kind="on">올릴 수 있음</Badge>} <span className="note">설치 {t.installed ?? "—"} · 최신 {t.latest ?? "—"}{t.name === "claude" && t.latest && " (npm 기준)"}</span> {t.canaryAgain && <span className="badge warn" title="agy 카드에서 카나리를 다시 돌리세요">카나리 다시</span>}
                <div className="mono muted wrap">{t.exe ?? "찾지 못함"}</div>
              </div>
              {t.whyNot ? <span className="muted note">{t.whyNot}</span>
                : <button type="button" className="btn" disabled={blocked || (!t.install && same)} onClick={() => void update(t)}>{doing === t.name ? `${t.install ? "설치하는" : "올리는"} 중… (최대 5분)` : t.install ? "설치" : same ? "최신" : "올리기"}</button>}
            </li>
          );
        })}
      </ul>
      {last && <p className="muted note">마지막 {last.install ? "설치" : "올리기"} {shortTime(last.at)} · {last.label} · {last.before ?? "?"} → {last.after ?? "?"} · {last.ok ? "성공" : "실패"}</p>}
      {last?.output && <details key={last.at} open={!last.ok}><summary className="muted note">출력</summary><pre className="out">{last.output}</pre></details>}
      {data.toolsCheckedAt && <p className="muted note">마지막 확인 {shortTime(data.toolsCheckedAt)}</p>}
    </Section>
  );
}

function CliTest({ data: { cli }, reload }: { data: ConnectJson; reload: () => void }) {
  const save = useSave(reload);
  const test = cli.lastTest;
  const running = save.busy || cli.running;
  return (
    <Section id="cli" title="claude CLI · 카드 자가 시험" badge={cli.needsCheck ? <Badge kind="warn">확인 필요</Badge> : cli.checked && <Badge kind="ok">확인함</Badge>} warn={cli.needsCheck} save={save}
      desc="승인 · 질문 카드는 claude CLI가 주고받는 모양에 기대요. CLI가 바뀌면 자가 시험으로 확인하세요."
      action={<button type="button" className={cli.needsCheck ? "btn primary" : "btn"} disabled={running} onClick={() => void save.run("CliSelfTest")}>{running ? "시험 중… (최대 2분)" : "카드 자가 시험"}</button>}>
      <p>지금 본 판 <b>{cli.seen ?? "아직 모름"}</b> · 확인한 판 <b>{cli.checked ?? "없음"}</b>{cli.checkedAt && ` (${shortTime(cli.checkedAt)})`}</p>
      {test && (
        <>
          <p className="muted note">마지막 자가 시험 {shortTime(test.at)} · 판 {test.version ?? "?"} · {test.passed ? "통과" : "통과 못 함"}{test.error && ` — ${test.error}`}</p>
          <ul className="cli-steps">{test.steps.map((s) => <li key={s.name} className={s.state === "통과" ? "ok" : s.state === "실패" ? "err" : "warn-text"}>{s.name}: {s.state}{s.detail && ` — ${s.detail}`}</li>)}</ul>
        </>
      )}
      <More>임시 폴더에서 haiku로 짧은 턴 하나를 돌려 앱이 카드에 자동으로 답해요 (토큰 조금).</More>
    </Section>
  );
}

function Outside({ data, setData, reload }: { data: ConnectJson; setData: SetData<ConnectJson>; reload: () => void }) {
  const save = useSave(reload);
  const on = data.outsideFolders.filter((f) => f.on).length;
  const store = (name: string, part: Partial<OutsideFolderJson>) => {
    const outsideFolders = data.outsideFolders.map((f) => (f.name === name ? { ...f, ...part } : f));
    const names = (list: OutsideFolderJson[]) => list.map((f) => f.name);
    void saveShown(save, setData, { outsideFolders: data.outsideFolders }, { outsideFolders }, "OutsideWorkspaces",
      { names: names(outsideFolders.filter((f) => f.on)), reads: names(outsideFolders.filter((f) => f.reads)) });
  };
  // 켜는 쪽만 확인 — 한 번 누르면 바로 저장된다
  const toggle = (name: string, on: boolean) => {
    if (on && !confirm(`"${name}" 폴더의 방에서 밖에 물어볼 수 있게 할까요?\n물을 때마다 고른 말과 내 말, 이어 묻는 대화의 답이 OpenAI(Codex)와 Google(Gemini)로 나가요.`)) return;
    store(name, on ? { on } : { on, reads: false });
  };
  const toggleReads = (name: string, reads: boolean) => {
    if (reads && !confirm(`"${name}" 폴더의 방에서 물을 때 Codex와 Gemini가 그 폴더의 파일을 스스로 골라 읽게 할까요?\n읽은 내용이 OpenAI와 Google로 나가요. git이 무시하는 파일은 docs 폴더 말고는 읽지 못하고, .claude 같은 도구 설정 폴더도 읽지 못해요. .env 같은 비밀 파일은 이름으로만 가려요.`)) return;
    store(name, { reads });
  };
  return (
    <Section title="밖에 물어보기" badge={<Badge>{on ? `켠 폴더 ${on}개` : "꺼짐"}</Badge>} desc="방에서 고른 말과 내 말을 Codex · Gemini에 바로 물을 작업 폴더를 골라요." warn={!!data.outsideError} save={save} also="OpenAI GPT Google Antigravity agy">
      <p className="callout"><b>고른 말과 내 말, 이어 묻는 대화의 답이 OpenAI와 Google로 나가요.</b> 사내 자료를 다루는 폴더에서는 켜지 마세요.</p>
      <More>켠 폴더의 방에서는 폰에서도 물을 수 있어요. 고르지 않은 대화는 보내지 않고, 답은 같이 보기로 보내기 전에는 지휘자가 읽지 않아요. 처음에는 고른 폴더가 없어요. 파일 읽기는 폴더마다 따로 켜고, 켜도 고치거나 명령을 돌리지는 못해요. 앞 물음 때와 켜짐이 다르면 새 대화로 시작하고, 끄면 쓰던 답은 멈춰요.</More>
      {data.outsideError && <Warn>{data.outsideError}</Warn>}
      {data.outsideGeminiOff && <p className="muted note wrap">Gemini에는 지금 물을 수 없어요: {data.outsideGeminiOff}</p>}
      <ul className="set-rows">{data.outsideFolders.map((f) => (
        <li key={f.name}>
          <Toggle name="names" value={f.name} checked={f.on} onChange={(on) => toggle(f.name, on)}><b className="grow wrap">{f.name}</b></Toggle>
          {f.on && <Toggle name="reads" value={f.name} checked={f.reads} onChange={(on) => toggleReads(f.name, on)}><span className="grow">파일 읽기</span></Toggle>}
        </li>
      ))}</ul>
    </Section>
  );
}

function Codex({ data, setData, reload }: { data: ConnectJson; setData: SetData<ConnectJson>; reload: () => void }) {
  const save = useSave(reload);
  const toggle = (name: string, on: boolean) => {
    // 켜는 쪽만 확인 — 한 번 누르면 바로 저장된다
    if (on && !confirm(`"${name}" 폴더에서 Codex 방을 만들 수 있게 할까요?\nCodex는 어느 단계든 디스크 전체를 읽을 수 있어요. 작업 폴더 밖 파일도 읽어 OpenAI로 보낼 수 있어요.`)) return;
    const codexFolders = data.codexFolders.map((f) => (f.name === name ? { ...f, on } : f));
    void saveShown(save, setData, { codexFolders: data.codexFolders }, { codexFolders }, "CodexWorkspaces", { names: codexFolders.filter((f) => f.on).map((f) => f.name) });
  };
  return (
    <Section title="Codex" badge={<Badge>{data.codexFolders.some((f) => f.on) ? `켠 폴더 ${data.codexFolders.filter((f) => f.on).length}개` : "꺼짐"}</Badge>} desc="Codex 방을 만들 작업 폴더를 골라요." warn={!!data.codexError} save={save} also="OpenAI GPT">
      <p className="callout"><b>Codex는 어느 단계든 디스크 전체를 읽고, 작업 폴더 밖 파일도 OpenAI로 보낼 수 있어요.</b> 사내 자료가 있는 PC에서는 켜지 마세요.</p>
      <More>Codex 방은 OpenAI Codex CLI가 지휘하고, ChatGPT 로그인(터미널에서 <code>codex login</code>)으로 돌아요. 처음에는 고른 폴더가 없어요.</More>
      {data.codexError && <Warn>{data.codexError}</Warn>}
      <p className="muted note wrap">실행 파일: {data.codexExe ?? "찾지 못함 — npm i -g @openai/codex (또는 '경로' 카드에서 고르기)"} · 모델: {data.codexModels.join(", ") || "목록 없음 (Codex 기본만)"}</p>
      <ul className="set-rows">{data.codexFolders.map((f) => <li key={f.name}><Toggle name="names" value={f.name} checked={f.on} onChange={(on) => toggle(f.name, on)}><b className="grow wrap">{f.name}</b></Toggle></li>)}</ul>
    </Section>
  );
}
