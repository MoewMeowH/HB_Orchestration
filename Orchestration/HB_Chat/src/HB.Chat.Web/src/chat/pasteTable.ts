/** 입력칸에 넣는 시간은 줄 수보다 빨리 는다 (500줄 0.2초, 2,000줄 2.4초). */
export const MaxTableRows = 500;

const Skipped = "script, style, template, noscript, title";
const Gap = "p, h1, h2, h3, h4, h5, h6, pre, blockquote, ul, ol, table";
const Block = "div, li, tr, dl, dt, dd, hr, section, article, header, footer, main, aside, nav, figure, figcaption, address";
const Kept = "\u0001"; // <pre> 안의 빈칸 — 줄 앞뒤 빈칸을 지울 때 남게

/**
 * 복사한 HTML에 표가 있으면 표를 Markdown으로 바꾼 글 전체와 표 줄 수. 표가 없으면 null, 줄이 상한을 넘으면 글은 비운다.
 * 믿을 수 없는 글이라 읽기만 한다 — DOMParser 문서는 스크립트를 돌리지 않고 그림도 받지 않는다.
 */
export function tableText(html: string): { text: string; rows: number } | null {
  if (!/<table/i.test(html)) return null;
  const body = new DOMParser().parseFromString(html, "text/html").body;
  const tables = [...body.querySelectorAll("table")].filter(isData);
  if (tables.length === 0) return null;
  const rows = tables.reduce((n, t) => n + rowsOf(t).length, 0);
  return { text: rows > MaxTableRows ? "" : tidy(read(body)), rows };
}

/** 자료 표인지 — 한 칸짜리와 안에 표가 든 것은 자리를 잡는 표다. */
const isData = (t: HTMLTableElement) => !t.querySelector("table") && rowsOf(t).reduce((n, r) => n + r.cells.length, 0) > 1;
const rowsOf = (t: HTMLTableElement) => [...t.rows].filter((r) => r.style.display !== "none" && r.cells.length > 0); // 엑셀이 너비를 맞추려고 넣는 숨은 줄

const tidy = (s: string) => s.replace(/ *\n */g, "\n").replace(/ {2,}/g, " ").replace(/\n{3,}/g, "\n\n").trim().replaceAll(Kept, " ");

function read(box: Node): string {
  let out = "";
  for (const at of box.childNodes) {
    if (at instanceof Text) out += at.parentElement?.closest("pre") ? at.data.replaceAll(" ", Kept) : at.data.replace(/\s+/g, " ");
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
  const rows = rowsOf(table);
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
  const width = Math.max(...grid.map((g) => g.length));
  const line = (cells: string[]) => `| ${cells.join(" | ")} |`;
  const [head, ...rest] = grid.map((g) => line(Array.from({ length: width }, (_, i) => g[i] ?? "")));
  return [head, line(Array<string>(width).fill("---")), ...rest].join("\n");
}
