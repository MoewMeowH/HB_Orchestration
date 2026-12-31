using Microsoft.AspNetCore.Mvc;

namespace HB.Chat.Pages;

/// <summary>폰의 "다시 빌드하고 켜기" 단추. Started는 이 서버가 켜진 때, Result는 아직 보지 않은 결과.</summary>
public sealed record RebuildJson(DateTimeOffset Started, RebuildResult? Result);

/// <summary>앱을 끄면 멈출 일. Counts는 종류마다의 수, Text는 물을 때 보일 글이고 멈출 것이 없으면 null.</summary>
public sealed record RebuildStopsJson(IReadOnlyList<int> Counts, string? Text);

/// <summary>폰에서 다시 빌드하고 켜기 (<see cref="AppRebuild"/>).</summary>
public sealed partial class IndexModel
{
    public IActionResult OnGetRebuildStopsJson([FromServices] AgyRelay agy, [FromServices] Terminals terminals) => Json(Stops(agy, terminals));

    /// <param name="counts">물을 때 보인 멈출 일의 수. 그 뒤 하나라도 늘었으면 하지 않고 다시 묻게 한다.</param>
    public async Task<IActionResult> OnPostRebuild([FromServices] AppRebuild rebuild, [FromServices] AgyRelay agy, [FromServices] Terminals terminals, int[] counts)
    {
        var now = Stops(agy, terminals);
        return Answer(now.Counts.Where((n, i) => n > counts.ElementAtOrDefault(i)).Any() ? $"그 사이 도는 일이 늘었어요 ({now.Text}). 다시 눌러 주세요."
            : await rebuild.AskAsync(HttpContext.RequestAborted));
    }

    public IActionResult OnPostRebuildSeen([FromServices] AppRebuild rebuild)
    {
        rebuild.Seen();
        return Answer(null);
    }

    private RebuildStopsJson Stops(AgyRelay agy, Terminals terminals)
    {
        var rooms = list.All();
        (string Name, int Count)[] work =
        [
            ("도는 턴", rooms.Count(r => r.Activity != RoomActivity.Idle)), ("백그라운드 작업", rooms.Sum(r => r.Background)),
            ("실행 중인 명령", rooms.Count(r => hub.ShellBusy(r.Id))), ("터미널", rooms.Sum(r => terminals.List(r.Id).Count(t => t.Running))),
            ("옆 질문", hub.SideAsks.Answering), ("밖에 물어본 답", hub.OutsideAsks.Writing().Count), ("카나리", agy.CanaryGoing ? 1 : 0),
        ];
        var text = string.Join(" · ", work.Where(w => w.Count > 0).Select(w => $"{w.Name} {w.Count}개"));
        return new([.. work.Select(w => w.Count)], text.Length == 0 ? null : text);
    }
}
