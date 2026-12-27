using Markdig;
using Markdig.Extensions.Mathematics;
using Markdig.Helpers;
using Markdig.Parsers;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Syntax;

namespace HB.Orchestration.ChatUi;

/// <summary>
/// 수식 $…$ · $$…$$. Markdig의 MathExtension과 다른 점 둘:
/// 한글이 바로 붙어도 수식으로 보고($x$는), HTML에 \(…\)가 아니라 쓴 글 그대로 남긴다 — 그리지 못한 식이나 안 그리는 화면(대시보드)에서는 그 글이 보인다.
/// </summary>
public sealed class DollarMath : IMarkdownExtension
{
    /// <summary>text[at]의 $에서 시작하는 글줄 수식이 끝나는 자리(닫는 $ 다음). 수식이 아니면 0, 닫는 $가 아직 없으면 -1.</summary>
    public static int End(ReadOnlySpan<char> text, int at)
    {
        if (at > 0 && (text[at - 1] == '$' || char.IsAsciiLetterOrDigit(text[at - 1]))) return 0; // 세기 전에 본다 — $가 길게 이어진 글에서 자리마다 끝까지 세지 않게
        var n = Run(text, at);
        var from = at + n;
        if (n > 2 || n == 1 && from < text.Length && char.IsWhiteSpace(text[from])) return 0; // "$ npm i", 표의 | $ | $ |
        for (var i = from; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '\\':
                    i++;
                    break;
                case '\n' or '`' when n == 1: // $HOME … `코드$` 같은 글
                    return 0;
                case '$' when Run(text, i) is var close && close >= n:
                    var tex = text[from..i];
                    var next = i + n < text.Length ? text[i + n] : ' ';
                    var fits = close == n && !tex.IsWhiteSpace()
                        && (n == 2 || !char.IsWhiteSpace(tex[^1])) // "값 $A와 $B"는 수식이 아니다
                        && !(char.IsAsciiLetterOrDigit(next) || next == '{' || next == '(' && tex[0] == '('); // $HOME/${USER} · $(pwd):$(pwd)
                    return fits ? i + n : 0;
            }
        }
        return -1;
    }

    /// <summary>$$로 시작해 그 줄에서 닫지 않은 줄 ($$만 있는 줄은 아니다) — 이어지는 $$만 있는 줄은 이것을 닫는다.</summary>
    public static bool OpensLine(ReadOnlySpan<char> line)
    {
        line = line.Trim();
        return line.Length > 2 && line.StartsWith("$$") && line[2..].IndexOf("$$") < 0;
    }

    /// <summary>$$ 블록을 닫는 줄 — $$만 있거나 식 뒤에 $$로 끝난다.</summary>
    public static bool ClosesLine(ReadOnlySpan<char> line) => line.TrimEnd().EndsWith("$$");

    private static int Run(ReadOnlySpan<char> text, int at)
    {
        var end = at;
        while (end < text.Length && text[end] == '$') end++;
        return end - at;
    }

    public void Setup(MarkdownPipelineBuilder pipeline)
    {
        pipeline.InlineParsers.Insert(0, new InlineMathParser());
        pipeline.BlockParsers.Insert(0, new BlockMathParser());
    }

    public void Setup(MarkdownPipeline pipeline, IMarkdownRenderer renderer)
    {
        if (renderer is not HtmlRenderer html) return;
        html.ObjectRenderers.Insert(0, new InlineRenderer());
        html.ObjectRenderers.Insert(0, new BlockRenderer());
    }

    private sealed class InlineMathParser : InlineParser
    {
        public InlineMathParser() => OpeningCharacters = ['$'];

        public override bool Match(InlineProcessor processor, ref StringSlice slice)
        {
            var from = slice.Start;
            var end = End(slice.Text.AsSpan(0, slice.End + 1), from);
            if (end <= 0) return false;
            var n = Run(slice.Text, from);
            var math = new MathInline
            {
                Span = new SourceSpan(processor.GetSourcePosition(from, out var line, out var column), processor.GetSourcePosition(end - 1)),
                Line = line,
                Column = column,
                Delimiter = '$',
                DelimiterCount = n,
                Content = new StringSlice(slice.Text, from + n, end - n - 1),
            };
            math.GetAttributes().AddClass("math");
            processor.Inline = math;
            slice.Start = end;
            return true;
        }
    }

    /// <summary>$$만 있는 줄로 여는 블록. Markdig는 닫는 줄도 $$만 있어야 해서, 한쪽만 제 줄에 있으면 뒤의 글을 모두 식으로 먹는다.</summary>
    private sealed class BlockMathParser : MathBlockParser
    {
        public override BlockState TryOpen(BlockProcessor processor) =>
            processor.CurrentBlock is ParagraphBlock above && IsOpen(above) ? BlockState.None : base.TryOpen(processor);

        /// <summary>이 문단의 마지막 $$ 줄이 아직 안 닫혔는지.</summary>
        private static bool IsOpen(ParagraphBlock above)
        {
            for (var i = above.Lines.Count - 1; i >= 0; i--)
            {
                var line = above.Lines.Lines[i].Slice.AsSpan();
                if (line.IndexOf("$$") >= 0) return OpensLine(line);
            }
            return false;
        }

        public override BlockState TryContinue(BlockProcessor processor, Block block)
        {
            var state = base.TryContinue(processor, block);
            if (state != BlockState.Continue || !ClosesLine(processor.Line.AsSpan())) return state;
            processor.Line.TrimEnd();
            processor.Line.End -= 2;
            ((MathBlock)block).ClosingFencedCharCount = 2;
            return BlockState.Break; // 이 줄까지 식이다
        }
    }

    private sealed class InlineRenderer : HtmlObjectRenderer<MathInline>
    {
        protected override void Write(HtmlRenderer renderer, MathInline math)
        {
            var mark = new string('$', math.DelimiterCount);
            if (renderer.EnableHtmlForInline) renderer.Write("<span").WriteAttributes(math).Write('>');
            renderer.Write(mark).WriteEscape(ref math.Content).Write(mark);
            if (renderer.EnableHtmlForInline) renderer.Write("</span>");
        }
    }

    private sealed class BlockRenderer : HtmlObjectRenderer<MathBlock>
    {
        protected override void Write(HtmlRenderer renderer, MathBlock math)
        {
            renderer.EnsureLine();
            renderer.Write("<div").WriteAttributes(math).WriteLine(">$$");
            renderer.WriteLeafRawLines(math, true, true);
            renderer.Write(math.ClosingFencedCharCount > 0 ? "$$" : "").WriteLine("</div>"); // 안 닫힌 것은 그리지 않게 그대로 둔다
        }
    }
}
