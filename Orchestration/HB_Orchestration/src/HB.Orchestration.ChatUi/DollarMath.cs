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
        var n = Run(text, at);
        var from = at + n;
        if (n > 2 || at > 0 && (text[at - 1] == '$' || char.IsAsciiLetterOrDigit(text[at - 1]))) return 0;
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
                    var fits = close == n && !tex.IsWhiteSpace()
                        && (n == 2 || char.IsWhiteSpace(tex[0]) == char.IsWhiteSpace(tex[^1])) // "값 $A와 $B"는 수식이 아니다
                        && !(i + n < text.Length && char.IsAsciiLetterOrDigit(text[i + n]));
                    return fits ? i + n : 0;
            }
        }
        return -1;
    }

    private static int Run(ReadOnlySpan<char> text, int at)
    {
        var end = at;
        while (end < text.Length && text[end] == '$') end++;
        return end - at;
    }

    public void Setup(MarkdownPipelineBuilder pipeline)
    {
        pipeline.InlineParsers.Insert(0, new InlineMathParser());
        pipeline.BlockParsers.Insert(0, new MathBlockParser());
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
