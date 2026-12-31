using System.Diagnostics;
using System.Text.RegularExpressions;

namespace HB.Chat.Desktop;

/// <summary>
/// 다시 빌드하고 켜기: 새 콘솔에서 `HB_Chat_Desktop.bat --rebuild &lt;앱이 받은 인자&gt;`를 돌린다. 배치가 이 앱을 끄고(--exit) 빌드하고,
/// 오케스트레이션 서버 · 모드 · 에이전트 설정이 옛 판이면 맞춘 뒤(<see cref="RepoUpdate.PrepareAsync"/>) 같은 인자로 다시 켠다.
/// 폰에서 누른 것이면 PC 앞에 아무도 없으므로 배치가 키를 기다리지 않고, 다시 켜진 앱이 결과를 서버에 알린다.
/// </summary>
public static class RebuildCommand
{
    public const string BatchName = "HB_Chat_Desktop.bat";
    private const string UpdatedFromPrefix = "--updated-from=", PhoneMark = "--asked-from-phone";

    /// <summary>저장소의 배치. 못 찾으면 null (메뉴를 끈다).</summary>
    public static string? Batch(RepoLayout? layout) =>
        layout is not null && Path.Combine(layout.ChatRoot, BatchName) is var path && File.Exists(path) ? path : null;

    /// <summary>이렇게 다시 켜졌으면 앞 앱을 빌드한 커밋. 커밋 모양이 아니면 null.</summary>
    public static string? UpdatedFrom(IReadOnlyList<string> args) =>
        args.FirstOrDefault(a => a.StartsWith(UpdatedFromPrefix, StringComparison.Ordinal)) is { } arg
        && RepoUpdate.IsCommit(arg[UpdatedFromPrefix.Length..]) ? arg[UpdatedFromPrefix.Length..] : null;

    /// <summary>폰에서 눌러 다시 켜졌는지.</summary>
    public static bool FromPhone(IReadOnlyList<string> args) => args.Contains(PhoneMark);

    /// <summary>배치가 빌드 오류를 적는 파일 (폰에서 눌렀을 때만).</summary>
    public static string ErrorLog(DesktopSettings settings) => Path.Combine(settings.LogFolder, "rebuild-errors.log");

    /// <param name="updatedFrom">지금 앱을 빌드한 커밋 (모르면 null) — 다시 켜진 앱이 거기서부터 바뀐 것을 알린다.</param>
    /// <param name="phone">폰에서 눌렀다.</param>
    public static ProcessStartInfo Create(string batch, IReadOnlyList<string> args, DesktopSettings settings, string? updatedFrom, bool phone = false)
    {
        // 데이터 폴더는 푼 경로로 — 배치는 자기 폴더로 옮겨 가 상대 경로가 다른 곳이 되고, 그러면 --exit가 이 앱을 못 찾는다
        var forwarded = args.Where(a => !a.Equals("--rebuild", StringComparison.OrdinalIgnoreCase) && !a.StartsWith(UpdatedFromPrefix, StringComparison.Ordinal) && a != PhoneMark) // 배치가 다시 켤 때 그대로 넘긴 것
            .Select(a => a.StartsWith("--data=", StringComparison.OrdinalIgnoreCase) ? "--data=" + settings.DataFolder : a);
        if (updatedFrom is not null) forwarded = forwarded.Append(UpdatedFromPrefix + updatedFrom);
        if (phone) forwarded = forwarded.Append(PhoneMark);
        var line = string.Join(' ', new[] { Quote(batch), "--rebuild" }.Concat(forwarded.Select(Quote)));
        // 콘솔 없는 앱이 띄우므로 새 콘솔 창이 생긴다. /s: 바깥 따옴표 한 쌍만 벗기고 나머지는 그대로
        var info = new ProcessStartInfo("cmd.exe", $"/d /s /c \"{line}\"") { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(batch)! };
        info.Environment["CHAT_PORT"] = new Uri(settings.ChatUrl).Port.ToString();
        info.Environment["DASH_PORT"] = new Uri(settings.DashboardUrl).Port.ToString();
        if (phone) info.Environment["HB_REBUILD_ERRORS"] = ErrorLog(settings);
        return info;
    }

    /// <summary>폰에 알릴 결과. 제목은 폰 알림에도 쓰인다.</summary>
    /// <param name="buildFailed">빌드하지 못해 전에 빌드한 앱으로 켰다 (배치의 HB_BUILD_FAILED).</param>
    /// <param name="screenFailed">화면만 빌드하지 못했다 (배치의 HB_SCREEN_FAILED).</param>
    /// <param name="skipped">이미 떠 있어 빌드하지 않고 건너뛴 서버들 (배치의 HB_NOT_REBUILT), 없으면 빈 글.</param>
    /// <param name="errors"><see cref="ErrorLog"/>의 글, 없으면 빈 글.</param>
    /// <param name="matched">앱과 함께 맞춘 결과 (읽지 못했으면 null).</param>
    public static (bool Ok, string Title, string? Text) Outcome(bool buildFailed, bool screenFailed, string skipped, string errors, UpdateResult? matched)
    {
        if (!buildFailed)
        {
            var (ok, title, note) = skipped.Contains("chat server", StringComparison.Ordinal) ? (false, "다시 켰지만 채팅 서버는 빌드하지 못했어요", "PC에 이미 떠 있는 채팅 서버가 있어 전에 빌드한 것을 그대로 써요. PC에서 그것을 끄고 다시 해 주세요.")
                : screenFailed ? (false, "다시 켰지만 화면은 빌드하지 못했어요", "전에 빌드한 화면을 써요.")
                : matched is { Left: not Outdated.None } ? (false, $"다시 켰지만 옛 판이 남았어요 ({RepoUpdate.Names(matched.Left)})", null)
                : (true, "다시 빌드하고 켰어요", skipped.Contains("dashboard", StringComparison.Ordinal) ? "대시보드는 이미 떠 있어 빌드하지 않았어요." : (string?)null);
            var all = string.Join("\n\n", new[] { note }.Concat(matched?.Todo ?? []).Concat(matched?.Done ?? []).Where(t => t is not null)); // 길면 뒤가 잘린다 — 할 일이 먼저
            return (ok, title, Cut(all));
        }
        // "2:6>C:\폴더\파일.cs(12,3): error CS1002: 까닭 [C:\폴더\이름.csproj]"에서 파일 이름부터 까닭까지만
        var lines = errors.Split('\n').Select(l => Regex.Replace(l.Trim(), @"^(\d+(:\d+)?>)?(.*\\(?=[^\\]+\(\d+,\d+\)))?|\s*\[[^\[\]]*proj\]$", ""))
            .Where(l => l.Length > 0).Distinct().Take(MaxErrors);
        return (false, "빌드하지 못해 전에 빌드한 앱으로 켰어요", Cut(string.Join('\n', lines)));

        static string? Cut(string text) => text.Length == 0 ? null : text.Length > MaxText ? text[..MaxText] + "…" : text;
    }

    private const int MaxErrors = 3, MaxText = 800;

    /// <summary>따옴표로 감싼다. 끝의 \ 는 겹쳐 쓴다 — 하나면 닫는 따옴표가 글자가 된다.</summary>
    private static string Quote(string arg) => $"\"{arg}{new string('\\', arg.Length - arg.TrimEnd('\\').Length)}\"";
}
