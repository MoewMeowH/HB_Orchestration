import type { UnityJson } from "../api-types";
import { phone } from "../shared/nav";
import { useAction } from "../shared/useAction";

const Shown = 3;

/** Unity 컴파일 확인 줄: 코드를 고친 답 뒤에 앱이 열려 있는 에디터에서 본 결과. 고치기는 단추를 눌러야 한다. */
export function UnityCheckLine({ room, line }: { room: string; line: UnityJson }) {
  const { busy, error, run } = useAction(room);
  const button = (label: string, handler: string, title: string) => !phone &&
    <button type="button" className="link" disabled={busy} title={title} onClick={() => void run(handler, { line: line.id })}>{label}</button>;
  const rest = line.errors.slice(Shown), unseen = line.total - line.errors.length;
  return (
    <div className="system unity-line" role="status">
      {line.text}
      {line.canFix && button("고쳐 달라고 하기", "UnityFix", "지휘자에게 이 오류를 고쳐 달라고 보내요")}
      {line.canRecheck && button("다시 확인", "UnityRecheck", "열려 있는 에디터에서 다시 컴파일해 봐요")}
      {line.canRecheck && button("닫기", "UnityDismiss", "이 줄을 없애요")}
      {line.errors.length > 0 && <Errors items={line.errors.slice(0, Shown)} />}
      {rest.length > 0 && (
        <details>
          <summary>{line.total - Shown}개 더 보기</summary>
          <Errors items={rest} />
          {unseen > 0 && <div>이 밖에 {unseen}개가 더 있어요</div>}
        </details>
      )}
      {error && <div className="error-line" role="alert">{error}</div>}
    </div>
  );
}

const Errors = ({ items }: { items: string[] }) => <ul className="mono">{items.map((e, i) => <li key={i}>{e}</li>)}</ul>;
