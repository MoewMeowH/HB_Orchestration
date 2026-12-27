using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace HB.Chat;

/// <summary>고르기 답. Why가 있으면 고르지 못한 까닭이고 Picks는 비었다. Picks는 짚은 요소, 그다음은 바깥 요소 차례 (가리키기만 했으면 짚은 것 하나).</summary>
public sealed record BrowserPickJson(string? Why, IReadOnlyList<PickedJson> Picks);

/// <summary>고른 요소 하나. 자리와 크기는 화면에 대한 0~1 비율. Text는 입력칸에 붙일 글 (누른 때만).</summary>
public sealed record PickedJson(string Label, double Left, double Top, double Width, double Height, string? Text);

/// <summary>페이지에서 읽은 그대로 (<see cref="PickedElement.ReadScript"/>). 글은 모두 페이지가 정한 것이다.</summary>
internal sealed record PageRead(string? Url, double[] Base, IReadOnlyList<PageElement> Items);

internal sealed record PageName(string Tag, string? Type, string? Id, IReadOnlyList<string> Classes);

internal sealed record PageElement(PageName Name, double[] Rect, IReadOnlyList<PageName>? Path, string? Text, string? Aria, string? Title, string? Placeholder,
    string? FontSize, string? Color, string? Background, string? Padding);

/// <summary>
/// 화면에서 짚은 요소를 입력칸에 붙일 글로 만든다. 페이지 글이 사용자 말 안에 들어가므로 <see cref="Clean"/>을 거쳐 ` ` 안에만 넣는다.
/// </summary>
internal static partial class PickedElement
{
    private const int NameChars = 40, TextChars = 80, AddressChars = 200, MaxClasses = 4;

    /// <summary>
    /// 노드를 this로 받아 정해 둔 것만 읽는다. 적힌 값(value) · 편집 칸과 목록의 글 · data-* · href · 안 보이는 글은 내보내지 않는다.
    /// 안 보이는 글: 투명 · 잘림 · 화면 밖 · 크기 0. 바탕과 같은 색이거나 다른 것에 덮인 글은 가리지 못한다.
    /// 속성과 부모는 prototype으로 읽는다 — form 안에 name="id"인 칸이 있으면 form.id가 그 칸이 된다.
    /// </summary>
    internal const string ReadScript = """
        function (press) {
          const get = (proto, name) => { const g = Object.getOwnPropertyDescriptor(proto, name).get; return (x) => g.call(x); };
          const E = Element.prototype, N = Node.prototype;
          const tag = get(E, "localName"), kind = get(N, "nodeType"), parent = get(N, "parentNode"), first = get(N, "firstChild"), next = get(N, "nextSibling");
          const data = get(CharacterData.prototype, "data"), host = get(ShadowRoot.prototype, "host"), type = get(HTMLInputElement.prototype, "type");
          const typed = get(HTMLInputElement.prototype, "value"), written = get(HTMLTextAreaElement.prototype, "value");
          const cut = (s, n) => (s ?? "").slice(0, n).toWellFormed();
          const attr = (x, n) => cut(E.getAttribute.call(x, n), 300);
          const is = (x, css) => E.matches.call(x, css);
          const rect = (x) => { const r = E.getBoundingClientRect.call(x); return [r.x, r.y, r.width, r.height]; };
          const up = (x) => { const p = parent(x); return !p ? null : kind(p) === 1 ? p : p instanceof ShadowRoot ? host(p) : null; };
          const root = (x) => ["body", "html"].includes(tag(x));
          const name = (x) => ({ tag: tag(x), type: x instanceof HTMLInputElement ? type(x) : null, id: attr(x, "id"), classes: attr(x, "class").split(/\s+/).filter(Boolean).slice(0, 4) });

          const value = (x) => x instanceof HTMLTextAreaElement ? written(x)
            : x instanceof HTMLInputElement && !["button", "submit", "reset", "image", "checkbox", "radio", "range", "color"].includes(type(x)) ? typed(x) : "";
          /** 이름표. 칸에 적힌 값을 그대로 베낀 것이면 뺀다. */
          const label = (x, n) => { const v = value(x).trim(); return v && (E.getAttribute.call(x, n) ?? "").includes(v) ? "" : attr(x, n); };
          const clear = (c) => c.opacity < 0.1;
          const editable = (c) => c.webkitUserModify !== "read-only";

          const text = (from) => {
            if (document.designMode === "on") return "";
            for (let x = from; x; x = up(x)) { const c = getComputedStyle(x); if (clear(c) || editable(c)) return ""; } // 편집기 안의 못 고치는 조각도 적은 글이다
            const screen = [0, 0, innerWidth, innerHeight];
            const range = document.createRange();
            const cross = (a, [l, t, r, b]) => [Math.max(a[0], l), Math.max(a[1], t), Math.min(a[2], r), Math.min(a[3], b)];
            const seen = (n, view) => {
              range.selectNodeContents(n);
              return [...range.getClientRects()].some((q) => { const [l, t, r, b] = cross(view, [q.left, q.top, q.right, q.bottom]); return r - l > 1 && b - t > 1; });
            };
            let s = "", left = 2000;
            const put = (t) => { t = t.slice(0, 3000).replace(/\s+/g, " "); s += s.endsWith(" ") ? t.trimStart() : t; };
            const walk = (x, view) => {
              if (is(x, "input,textarea,select,datalist,script,style,template,noscript,canvas,video,audio,object")) return;
              const c = getComputedStyle(x);
              if (c.display === "none" || editable(c) || c.webkitTextSecurity !== "none" || clear(c)) return;
              if (c.position === "absolute" && c.clip !== "auto" || /^inset\((50|100)%/.test(c.clipPath)) return; // 화면 낭독기용으로 숨긴 글
              if (c.position === "fixed") view = screen;
              if (c.overflowX !== "visible" && c.display !== "inline" && c.display !== "contents") { const [l, t, w, h] = rect(x); view = cross(view, [l, t, l + w, t + h]); }
              if (c.display !== "inline") put(" ");
              for (let n = first(x); n && s.length < 300 && left-- > 0; n = next(n)) {
                if (kind(n) === 1) walk(n, view);
                else if (kind(n) === 3 && c.visibility === "visible") put(!data(n).trim() ? " " : seen(n, view) ? data(n) : "");
              }
              if (c.display !== "inline") put(" ");
            };
            walk(from, screen);
            return cut(s, 300);
          };
          const read = (x) => {
            const small = { name: name(x), rect: rect(x) };
            if (!press) return small;
            const path = [];
            for (let p = x; p && path.length < 5 && (p === x || !root(p)); p = up(p)) path.unshift(name(p));
            const c = getComputedStyle(x);
            return { ...small, path, text: text(x), aria: label(x, "aria-label"), title: label(x, "title"), placeholder: label(x, "placeholder"),
              fontSize: c.fontSize, color: c.color, background: c.backgroundColor, padding: c.padding };
          };

          if (kind(this) !== 1) return null;
          let at = this;
          for (let x = this; x; x = up(x))
            if (is(x, "a,button,input,select,textarea,summary,[role=button],[role=link],[role=tab],[role=menuitem],[role=option],[role=switch],[role=checkbox],[role=radio]")) { at = x; break; }
          const items = [read(at)];
          for (let x = up(at), last = rect(at); press && x && !root(x) && items.length < 7; x = up(x)) {
            const r = rect(x);
            if (r.every((v, i) => Math.abs(v - last[i]) < 1)) continue; // 크기가 같은 껍데기
            items.push(read(x));
            last = r;
          }
          return JSON.stringify({ url: location.href, base: rect(this), items });
        }
        """;

    /// <summary>테두리에 붙는 짧은 이름 (button#pay · 130×36).</summary>
    public static string Label(PageElement e) =>
        Name(e.Name with { Classes = string.IsNullOrEmpty(e.Name.Id) ? [.. e.Name.Classes.Take(1)] : [] }) + $" · {Size(e.Rect)}";

    /// <summary>입력칸에 붙일 글. 앞줄(무엇이고 페이지 글이라는 말)은 화면이 인용 제목으로 붙인다.</summary>
    /// <param name="left">화면에서의 자리 (iframe 안이면 e.Rect와 다르다).</param>
    /// <param name="frame">iframe 안의 요소면 그 iframe 주소.</param>
    public static string Text(PageElement e, double left, double top, int width, int height, string? address, string? frame)
    {
        var lines = new List<string> { $"`{Name(e.Name)}`" + Tick(" · 글 ", e.Text) };
        var names = new[] { Tick("aria-label ", e.Aria), Tick("title ", e.Title), Tick("placeholder ", e.Placeholder) }.Where(n => n.Length > 0).ToList();
        if (names.Count > 0) lines.Add("이름표: " + string.Join(" · ", names));
        lines.Add($"자리: `{string.Join(" > ", (e.Path ?? []).Select(Name))}`");
        if (Address(address) is { Length: > 0 } a) lines.Add($"주소: `{a}`");
        if (Address(frame) is { Length: > 0 } f) lines.Add($"iframe 주소: `{f}`");
        lines.Add($"화면: {Px(left)},{Px(top)} · {Size(e.Rect)} (화면 {width}×{height})");
        lines.Add("모양:" + Tick(" 글자 ", e.FontSize) + Tick(" ", e.Color) + Tick(" · 바탕 ", e.Background) + Tick(" · 안쪽 여백 ", e.Padding));
        return string.Join('\n', lines);
    }

    /// <summary>주소에서 앞부분과 경로만 — ? 뒤 · # 뒤 · 계정에는 토큰이 들어 있기도 하다. 경로에서도 토큰 같은 조각은 …로 바꾼다.</summary>
    internal static string Address(string? url) =>
        !Uri.TryCreate(url, UriKind.Absolute, out var u) ? ""
        : u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps ? Clean($"{u.Scheme}://{u.Authority}{string.Join('/', u.AbsolutePath.Split('/').Select(s => TokenLike().IsMatch(s) ? "…" : Uri.UnescapeDataString(s)))}", AddressChars)
        : u.Scheme + ":";

    /// <summary>숫자가 섞인 16자 넘는 덩어리, UUID, 대문자 · 소문자 · 숫자가 다 든 20자 넘는 조각.</summary>
    [GeneratedRegex(@"(?=[A-Za-z]{0,15}[0-9])[A-Za-z0-9]{16}|[0-9A-Fa-f]{8}-([0-9A-Fa-f]{4}-){3}[0-9A-Fa-f]{12}|^(?=.*[a-z])(?=.*[A-Z])(?=.*[0-9])[\w.~-]{20,}$")]
    private static partial Regex TokenLike();

    /// <summary>
    /// 페이지 글을 한 줄로 다듬는다: 빈칸류는 빈칸 하나로, 제어 · 안 보이는 · 방향을 바꾸는 · 짝이 깨진 글자는 지우고, ` 는 '로, 길면 자른다.
    /// 줄이 바뀌면 인용 밖으로 나가고, `가 있으면 페이지 글이라는 표시 밖으로 나간다.
    /// </summary>
    internal static string Clean(string? text, int max)
    {
        var sb = new StringBuilder();
        var count = 0;
        var space = false;
        foreach (var r in (text ?? "").EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(r)) { space = sb.Length > 0; continue; }
            if (IsUnseen(r)) continue;
            if (count + (space ? 1 : 0) >= max) return sb.Append('…').ToString();
            if (space) { sb.Append(' '); count++; space = false; }
            sb.Append(r.Value == '`' ? "'" : r.ToString());
            count++;
        }
        return sb.ToString();
    }

    private static bool IsUnseen(Rune r) =>
        r == Rune.ReplacementChar
        || Rune.GetUnicodeCategory(r) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned
        // 분류로는 글자 · 기호지만 보이지 않는 것 (한글 채움 글자, 모양 고르기 글자, 빈 점자 등)
        || r.Value is 0x034F or 0x115F or 0x1160 or 0x17B4 or 0x17B5 or (>= 0x180B and <= 0x180F) or 0x2800 or 0x3164 or (>= 0xFE00 and <= 0xFE0F) or 0xFFA0 or (>= 0xE0000 and <= 0xE0FFF);

    private static string Name(PageName n) =>
        Clean(n.Tag, NameChars)
        + (n.Type is { Length: > 0 } type ? $"[{Clean(type, NameChars)}]" : "")
        + (Clean(n.Id, NameChars) is { Length: > 0 } id ? "#" + id : "")
        + string.Concat(n.Classes.Take(MaxClasses).Select(c => Clean(c, NameChars)).Where(c => c.Length > 0).Select(c => "." + c));

    /// <summary>앞말 + `페이지 글`. 글이 비면 앞말도 없다.</summary>
    private static string Tick(string before, string? text) => Clean(text, TextChars) is { Length: > 0 } t ? $"{before}`{t}`" : "";

    private static int Px(double v) => (int)Math.Round(v);
    private static string Size(double[] rect) => $"{Px(rect[2])}×{Px(rect[3])}";
}
