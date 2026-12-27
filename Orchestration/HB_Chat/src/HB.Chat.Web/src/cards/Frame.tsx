import { useEffect, useRef, useState, type KeyboardEvent, type ReactNode } from "react";
import { flushSync } from "react-dom";
import { errorText, HttpError, post } from "../shared/api";
import { mini } from "../shared/nav";
import { dropHeldKey } from "../shared/shortcuts";
import { useDraft } from "./drafts";

/** 모든 카드의 틀: 제목 · 남은 시간. 답이 필요한 카드는 모양과 단추 말이 같다. */
export function Frame({ title, expires, id, children }: { title: string; expires: string; id: string; children: ReactNode }) {
  return (
    <section className="approve-card" data-card={id} aria-label={title}>
      <div className="approve-head"><span>{title}</span><Countdown until={expires} /></div>
      {children}
    </section>
  );
}

function Countdown({ until }: { until: string }) {
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    const timer = setInterval(() => setNow(Date.now()), 1000);
    return () => clearInterval(timer);
  }, []);
  const s = Math.max(0, Math.round((Date.parse(until) - now) / 1000));
  return <span className="left">남은 시간 {Math.floor(s / 60)}:{String(s % 60).padStart(2, "0")}</span>;
}

/** 카드에 답하기. 보내는 동안과 답이 받아들여진 뒤(끝남 알림을 기다리는 동안)는 잠근다. */
export function useAnswer(room: string, id: string, onClose: (id: string) => void) {
  const [locked, setLocked] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const sending = useRef(false); // 같은 순간의 두 번 누르기는 다시 그리기 전이라 locked로 못 막는다
  const send = async (handler: "Approve" | "Answer", fields: Record<string, string>) => {
    if (sending.current) return;
    sending.current = true;
    setLocked(true);
    setError(null);
    try {
      await post(room, handler, fields);
    } catch (e) {
      if (e instanceof HttpError && e.status === 409) {
        // 다른 화면에서 이미 답함 — 실제 결과(끝남 알림)를 잠깐 기다렸다가, 안 오면 닫기만
        setTimeout(() => onClose(id), 3000);
        return;
      }
      sending.current = false;
      setLocked(false);
      setError(errorText(e));
    }
  };
  /** 승인 카드의 답. extra는 고친 값(모델 · 새 방). */
  const allow = (choice: "allow" | "turn" | "folder" = "allow", extra: Record<string, string> = {}) => void send("Approve", { approval: id, choice, ...extra });
  const deny = (reason: string) => void send("Approve", { approval: id, choice: "deny", ...(reason.trim() ? { reason: reason.trim() } : {}) });
  return { locked, error, setError, send, allow, deny };
}

export const ErrorLine = ({ text }: { text: string | null }) => (text ? <div className="error-line" role="alert">{text}</div> : null);

interface DenyProps { id: string; locked: boolean; onDeny: (reason: string) => void; label?: string; placeholder?: string; toggle?: string }

/** 거절 단추와 이유 칸. 미니 창에서는 이유 칸을 접어 둔다 — 접어도 쓴 이유는 남고 함께 보낸다. */
export function DenyBox({ id, locked, onDeny, label = "거절", placeholder = "거절 이유 (선택, 지휘자에게 전해짐)", toggle = "사유 입력" }: DenyProps) {
  const [reason, setReason] = useDraft(id, "deny", () => "");
  const [open, setOpen] = useDraft(id, "deny-open", () => !mini);
  const box = useRef<HTMLInputElement>(null);
  const enter = (e: KeyboardEvent) => {
    if (e.key !== "Enter" || e.nativeEvent.isComposing) return;
    e.preventDefault();
    onDeny(reason);
  };
  const flip = () => {
    flushSync(() => setOpen(!open));
    box.current?.focus();
  };
  return (
    <div className="deny-box">
      {open && <input ref={box} className="reason" type="text" maxLength={500} placeholder={placeholder} aria-label={placeholder} value={reason} disabled={locked} onChange={(e) => setReason(e.target.value)} onKeyDown={enter} />}
      {mini && <button type="button" className="link deny-more" disabled={locked} aria-expanded={open} title={reason} onKeyDown={(e) => { if (e.key === "Enter") dropHeldKey(); }} /* 펴진 칸에 다시 들어가 거절하지 않게 */ onClick={flip}>{open ? "접기" : reason.trim() ? "사유 있음" : toggle}</button>}
      <button type="button" className="btn danger" disabled={locked} onClick={() => onDeny(reason)}>{label}</button>
    </div>
  );
}
