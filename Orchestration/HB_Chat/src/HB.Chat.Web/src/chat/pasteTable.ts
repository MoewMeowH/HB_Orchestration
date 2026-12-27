/** 입력칸에 넣는 시간은 줄 수보다 빨리 는다 (500줄 0.2초, 2,000줄 2.4초). */
const MaxTableRows = 500;
/** 이보다 많으면 어차피 입력칸의 글자 상한을 넘는다. 합친 칸 하나가 수십만 칸으로 펴지는 HTML에 탭이 멈추지 않게 만들기 전에 센다. */
const MaxTableCells = 40_000;

const Skipped = "script, style, template, noscript, title";
const Gap = "p, h1, h2, h3, h4, h5, h6, pre, blockquote, ul, ol, table";
const Block = "div, li, tr, dl, dt, dd, hr, section, article, header, footer, main, aside, nav, figure, figcaption, address";
const Kept = "\u0001", KeptTab = "\u0002"; // 줄이지 않을 빈칸 · 탭 (<pre> · &nbsp;) — 다 읽은 뒤 되돌린다

/**
 * 복사한 HTML에 표가 있으면 표를 Markdown으로 바꾼 글 전체. 표가 없으면 null, 너무 크면 바꾸지 않고 over가 까닭.
 * 믿을 수 없는 글이라 읽기만 한다 — DOMParser 문서는 스크립트를 돌리지 않고 그림도 받지 않는다.
 */
export function tableText(html: string): { text: string; over?: string } | null {
  if (!/<table/i.test(html)) return null;
  const body = new DOMParser().parseFromString(html, "text/html").body;
  const tables = [...body.querySelectorAll("table")].filter(isData);
  if (tables.length === 0) return null;
  if (tables.reduce((n, t) => n + rowsOf(t).length, 0) > MaxTableRows) return { text: "", over: `표가 ${MaxTableRows}줄을 넘어` };
  if (tables.reduce((n, t) => n + cellsOf(t), 0) > MaxTableCells) return { text: "", over: "표에 칸이 너무 많아" };
  return { text: tidy(read(body)).replaceAll(Kept, " ").replaceAll(KeptTab, "\t") };
}

/** 자료 표인지 — 한 칸짜리와 안에 표가 든 것은 자리를 잡는 표다. */
const isData = (t: HTMLTableElement) => !t.querySelector("table") && rowsOf(t).reduce((n, r) => n + r.cells.length, 0) > 1;
const isShown = (r: HTMLTableRowElement) => r.style.display !== "none" && r.cells.length > 0; // 엑셀이 너비를 맞추려고 숨은 줄을 넣는다
const rowsOf = (t: HTMLTableElement) => [...t.rows].filter(isShown);
/** 합친 칸을 편 칸 수. 한 줄만 넓어도 나머지 줄을 그 너비로 채운다. */
const cellsOf = (t: HTMLTableElement) => {
  const rows = [...t.rows], count = (r: HTMLTableRowElement, down: (c: HTMLTableCellElement) => number) => [...r.cells].reduce((n, c) => n + c.colSpan * down(c), 0);
  return Math.max(rows.reduce((n, r) => n + count(r, (c) => Math.min(c.rowSpan || rows.length, rows.length)), 0), rows.length * rows.reduce((n, r) => Math.max(n, count(r, () => 1)), 0));
};

const tidy = (s: string) => s.replace(/[ \u0001\u0002]+$/gm, "").replace(/\n +/g, "\n").replace(/ {2,}/g, " ").replace(/\n{3,}/g, "\n\n").trim();
const keep = (s: string) => s.replace(/[ \u00a0]/g, Kept).replaceAll("\t", KeptTab);

/** 빈칸을 그대로 두고 그린 글인지 — 코드 보기는 <pre> 대신 스타일로도 한다. */
function isPre(at: Element | null): boolean {
  const by = at?.closest<HTMLElement>("pre, [style*='white-space']");
  return !!by && (by.style.whiteSpace ? by.style.whiteSpace.startsWith("pre") : by.matches("pre"));
}

function read(box: Node): string {
  let out = "";
  for (const at of box.childNodes) {
    if (at instanceof Text) out += isPre(at.parentElement) ? keep(at.data) : at.data.replace(/[ \t\r\n\f]+/g, " ").replaceAll("\u00a0", Kept);
    else if (at instanceof Element && !at.matches(Skipped)) {
      if (at.matches("br")) out += "\n";
      else if (at instanceof HTMLTableElement && isData(at)) out += `\n\n${at.caption ? `${read(at.caption)}\n\n` : ""}${markdown(at)}\n\n`;
      else if (at.matches(Gap)) out += `\n\n${read(at)}\n\n`;
      else if (at.matches(Block)) out += `\n${read(at)}\n`;
      else if (at.matches("td, th")) out += `${read(at)} `;
      else out += read(at);
    }
  }
  return out;
}

/** 첫 줄이 머리 줄. 합친 칸은 첫 칸에만 글을 두고 나머지는 빈 칸으로 채운다. */
function markdown(table: HTMLTableElement): string {
  const rows = [...table.rows]; // rowSpan은 숨은 줄 · 빈 줄까지 센 수다 — 다 채운 뒤에 뺀다
  const grid: string[][] = rows.map(() => []);
  rows.forEach((row, r) => {
    let c = 0;
    for (const cell of row.cells) {
      while (grid[r]![c] !== undefined) c++;
      const down = cell.rowSpan || rows.length; // 0은 끝까지
      for (let y = r; y < Math.min(r + down, rows.length); y++)
        for (let x = c; x < c + cell.colSpan; x++) grid[y]![x] ??= "";
      grid[r]![c] = tidy(read(cell)).replace(/\n+/g, "<br>").replaceAll("|", "\\|");
      c += cell.colSpan;
    }
  });
  const shown = grid.filter((_, r) => isShown(rows[r]!));
  const width = Math.max(...shown.map((g) => g.length));
  const line = (cells: string[]) => `| ${cells.join(" | ")} |`;
  const [head, ...rest] = shown.map((g) => line(Array.from({ length: width }, (_, i) => g[i] ?? "")));
  return [head, line(Array<string>(width).fill("---")), ...rest].join("\n");
}
