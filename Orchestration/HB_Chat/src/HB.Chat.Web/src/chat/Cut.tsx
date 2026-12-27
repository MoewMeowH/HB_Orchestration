import type { CutJson } from "../api-types";
import { clock, shortTime } from "../shared/format";
import { useAction } from "../shared/useAction";

const when = (at: string) => (new Date(at).toDateString() === new Date().toDateString() ? clock(at) : shortTime(at));

/** 끊긴 답의 줄: 앱이 꺼졌거나 구독 한도에 걸려 끝나지 못한 답을 잇는다. 저절로 잇는 것은 예약한 답만. */
export function CutLine({ room, cut }: { room: string; cut: CutJson }) {
  const { busy, error, run } = useAction(room);
  const button = (label: string, handler: string, title: string) =>
    <button type="button" className="link" disabled={busy} title={title} onClick={() => void run(handler, { cut: cut.id })}>{label}</button>;
  return (
    <div className="system cut" role="status">
      {cut.text}{cut.resetsAt && !cut.reserveAt && ` · ${when(cut.resetsAt)}에 풀려요`}{cut.reserveAt && ` · ${when(cut.reserveAt)}에 이어서 해요`}
      {button(cut.reserveAt ? "지금 이어서 하기" : "이어서 하기", "Continue", "지휘자에게 끊긴 곳부터 이어서 해 달라고 보내요")}
      {cut.reserveAt
        ? button("예약 취소", "Unreserve", "저절로 이어서 하지 않아요")
        : cut.resetsAt && new Date(cut.resetsAt) > new Date() && button("풀리면 이어서 하기", "Reserve", "한도가 풀리고 1분 뒤에 저절로 이어서 해요 (앱이 켜져 있어야 해요)")}
      {!cut.reserveAt && button("닫기", "DismissCut", "이어서 하지 않고 이 줄을 없애요")}
      {cut.note && <div>{cut.note}</div>}
      {error && <div className="error-line" role="alert">{error}</div>}
    </div>
  );
}
