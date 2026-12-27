import { useEffect, useState } from "react";
import type { DataJson } from "../api-types";
import { errorText, postTo } from "../shared/api";
import { fileSize } from "../shared/format";
import { More } from "../shared/rules";
import { useJson } from "../shared/useRoomJson";
import { Loading, Section, Tiles, Warn, type TabProps } from "./parts";

/** onSize에는 지금 백업하면 담길 크기를 알린다 (왼쪽 분류의 요약). */
export function DataTab({ active, onSize }: TabProps & { onSize: (bytes: number) => void }) {
  const { data, error, reload } = useJson<DataJson>("/Settings?handler=DataJson", active, 0);
  const bytes = data?.bytes;
  useEffect(() => { if (bytes !== undefined) onSize(bytes); }, [bytes, onSize]);
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState<string | null>(null);
  const backup = async () => {
    setBusy(true);
    setFailed(null);
    try {
      const res = await postTo("/Settings?handler=Backup", {});
      const url = URL.createObjectURL(await res.blob());
      const link = document.createElement("a");
      link.href = url;
      link.download = /filename="?([^";]+)/.exec(res.headers.get("Content-Disposition") ?? "")?.[1] ?? "hbchat-backup.zip";
      link.click();
      setTimeout(() => URL.revokeObjectURL(url), 60_000);
    } catch (e) {
      setFailed(errorText(e));
    } finally {
      setBusy(false);
    }
  };
  if (!data) return <Loading error={error} onRetry={reload} />;
  return (
    <>
      <Loading has error={error} onRetry={reload} />
      <Tiles label="지금 백업하면 담길 것" tiles={[
        { to: "backup", label: "파일", value: `${data.files}개`, sub: "설정 · 첨부 · 색인" },
        { to: "backup", label: "세션 기록", value: `${data.sessions}개`, sub: "대화 본문" },
        { to: "backup", label: "압축 전 크기", value: fileSize(data.bytes), sub: "캐시 · 로그 빼고" },
        { to: "backup", label: "실행 중인 방", value: `${data.runningRooms}개`, sub: data.runningRooms > 0 ? "끝난 뒤 받기를 권해요" : "지금 받아도 돼요", kind: data.runningRooms > 0 ? "warn" : "ok" },
      ]} />
      <Section id="backup" title="데이터 백업" desc="방 목록 · 대화 · 첨부 · 설정을 zip 하나로 받아요." also="복원 내보내기"
        action={<button type="button" className="btn primary" disabled={busy} onClick={() => void backup()}>{busy ? "묶는 중…" : "백업 zip 받기"}</button>}>
        <p className="callout"><b>대화와 토큰이 들어 있을 수 있으니 다른 사람에게 보내지 마세요.</b></p>
        {data.runningRooms > 0 && <Warn>지금 실행 중인 방이 {data.runningRooms}개 있어요. 끝난 뒤 받기를 권해요 (실행 중인 대화는 그 순간까지만 담겨요).</Warn>}
        <More>방 색인 · Codex 방 대화 · 승인 기록 · 첨부 · 프로필 · 설정 파일(MCP 설정에 토큰이 있을 수 있어요)과, 이 앱 방들의 세션 기록(대화 본문) · 할 일이 담겨요. 브라우저 캐시 · 로그와 Codex 방의 스레드(~/.codex)는 빠져요. 복원은 zip 안 "복원 방법.txt"대로 복사해요.</More>
        {failed && <p className="error-line" role="alert">{failed}</p>}
      </Section>
    </>
  );
}
