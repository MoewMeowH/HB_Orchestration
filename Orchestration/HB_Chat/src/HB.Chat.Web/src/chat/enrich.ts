import { loadScript } from "../shared/loadScript";

declare global {
  interface Window {
    hljs?: { getLanguage(name: string): unknown; highlight(code: string, options: { language: string; ignoreIllegals: boolean }): { value: string } };
    katex?: { renderToString(tex: string, options: Record<string, unknown>): string };
  }
}

// 코드 하나의 상한 — 띄어쓰기 없이 길게 이어진 글은 짧아도 색칠이 몇 초씩 걸린다
const MaxCode = 20_000, LongRun = /[^\n]{2001}|\S{301}/;
// 식 하나의 상한. 깊이 겹친 식은 브라우저의 자리 잡기가 10초 넘게 멈춘다
const MaxTex = 2_000, MaxDrawn = 200_000, MaxDepth = 100;
// 한 말의 상한
const MaxAllTex = 10_000, MaxAllDrawn = 1_000_000;
/** 그리지 않는 명령: 매크로 만들기(짧은 글을 끝없이 불릴 수 있다) · 링크 · 그림 · HTML(trust가 막으면 빨간 명령 이름만 남는다). */
const Banned = /\\(?:[egx]?def|let|futurelet|global|long|(?:re)?newcommand|providecommand|href|url|includegraphics|html(?:Class|Id|Style|Data))(?![a-zA-Z])/;

/** 처음 나올 때 한 번 받는 라이브러리. used는 서버가 그린 HTML에 쓸 곳이 있는지. */
class Lib {
  ready = false;
  private loading: Promise<void> | null = null;
  constructor(readonly used: RegExp, private readonly files: () => Promise<unknown>) {}
  load(): Promise<void> {
    this.loading ??= this.files().then(() => { this.ready = true; }, () => { this.loading = null; }); // 못 받으면 원래 글로 보이고, 다음에 다시
    return this.loading;
  }
}

const highlight = new Lib(/<code class="language-/, () => loadScript("/lib/highlight/highlight.min.js")
  .then(() => Promise.all(["powershell", "dos", "glsl"].map((name) => loadScript(`/lib/highlight/${name}.min.js`)))));
const katex = new Lib(/ class="math[ "]/, () => Promise.all([loadScript("/lib/katex/katex.min.js"), new Promise<void>((done, fail) => {
  const css = document.createElement("link");
  css.rel = "stylesheet";
  css.href = "/lib/katex/katex.min.css";
  css.onload = () => done();
  css.onerror = () => { css.remove(); fail(new Error(css.href)); };
  document.head.append(css);
})]));

/** 이 HTML의 코드 · 수식을 그릴 준비가 됐으면 null, 아니면 받는 중인 것. 못 받아도 끝난다. */
export function preparing(html: string): Promise<unknown> | null {
  const missing = [highlight, katex].filter((lib) => !lib.ready && lib.used.test(html));
  return missing.length ? Promise.all(missing.map((lib) => lib.load())) : null;
}

/** 한 말에서 지금까지 그린 식의 양. */
export interface Drawn { tex: number; html: number }

/** 언어가 적힌 코드에 색을 입히고 수식을 그린다. 상한을 넘거나 못 그리는 것은 원래 글로 둔다. */
export function enrich(box: ParentNode, drawn: Drawn = { tex: 0, html: 0 }) {
  if (highlight.ready) box.querySelectorAll<HTMLElement>("pre > code[class*=language-]:not(.hljs)").forEach(color);
  if (!katex.ready) return;
  const math = [...box.querySelectorAll<HTMLElement>(".math:not(:has(> .tex))")];
  math.forEach((at) => draw(at, drawn));
  // 한 덩어리로 붙은 긴 식은 글줄에서 잘린다 — 제 줄로 내려 그 안에서 굴린다 (흐르는 중에는 아직 문서 밖이라 0으로 재인다)
  math.filter((at) => at.scrollWidth > at.clientWidth + 4).forEach((at) => at.classList.add("wide"));
}

function color(code: HTMLElement) {
  const text = code.textContent, language = /language-(\S+)/.exec(code.className)?.[1]; // ```&nbsp;면 빈칸뿐이라 없다
  if (!language || text.length > MaxCode || LongRun.test(text) || !window.hljs!.getLanguage(language)) return; // 언어를 짐작하지 않는다
  code.innerHTML = window.hljs!.highlight(text, { language, ignoreIllegals: true }).value;
  code.classList.add("hljs");
}

function draw(at: HTMLElement, drawn: Drawn) {
  const source = at.textContent, two = source.startsWith("$$");
  if (two && !(source.length > 4 && source.endsWith("$$"))) return; // 안 닫힌 블록
  const tex = two ? source.slice(2, -2) : source.slice(1, -1);
  if (tex.length > MaxTex || drawn.tex + tex.length > MaxAllTex || drawn.html > MaxAllDrawn || Banned.test(tex)) return;
  drawn.tex += tex.length;
  let html: string;
  try {
    html = window.katex!.renderToString(tex, { displayMode: at.matches("div, .display"), output: "html", throwOnError: true, strict: "ignore", trust: false, maxSize: 20 });
  } catch { return; } // 문법이 틀린 식
  if (html.length > MaxDrawn || depth(html) > MaxDepth) return;
  drawn.html += html.length;
  if (drawn.html > MaxAllDrawn) return;
  at.innerHTML = html;
  const raw = document.createElement("span"); // 원래 글 — 답장 인용 · 흐르는 글의 글자 수에 쓴다
  raw.className = "tex";
  raw.hidden = true;
  raw.textContent = source;
  at.prepend(raw);
  at.role = "math";
  at.ariaLabel = tex.trim();
}

function depth(html: string): number {
  let now = 0, most = 0;
  for (const tag of html.matchAll(/<(\/?)[a-z][^>]*?(\/?)>/g)) {
    if (tag[1]) now--;
    else if (!tag[2]) most = Math.max(most, ++now);
  }
  return most;
}

/** 상자 안 수식을 잠깐 원래 글($…$)로 바꿔 놓고 read가 읽은 것을 준다. */
export function withSource<T>(box: ParentNode, read: () => T): T {
  const all = [...box.querySelectorAll<HTMLElement>(".math > .tex")];
  const show = (source: boolean) => all.forEach((raw) => { raw.hidden = !source; (raw.nextElementSibling as HTMLElement).hidden = source; });
  show(true);
  try { return read(); } finally { show(false); }
}
