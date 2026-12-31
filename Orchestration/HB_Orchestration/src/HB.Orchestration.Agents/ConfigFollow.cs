using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HB.Orchestration.Agents;

/// <summary>
/// 새 판으로 맞출 때 HB_Orchestration.bat settings가 부르는 것 (MCP dll의 --config-follow). 원본 appsettings.json에서 바뀐 것을 사용 중 파일에 넣는다.
/// 이 PC에서 고치지 않은 값(기준과 같은 값)과 새로 생긴 것만 넣고, 고친 값 · 지운 것 · 이 PC에만 있는 것은 그대로 둔다 (<see cref="ConfigDrift.CompareValues"/>).
/// 기준은 마지막으로 맞춘 때의 원본(<see cref="Folder"/>)이다. publish가 옮기는 기준(확인한 때의 원본)과 따로 둔다 — 그쪽은 맞추지 않고 확인만 해도 옮겨진다.
/// 아직 맞춘 적이 없으면 그쪽 기준으로 하고, 원본과 다른 값은 모두 한 번 알린다.
/// 다 넣으면 두 기준을 지금 원본으로 옮긴다 — 안 옮기면 그 뒤 이 PC에서 일부러 옛 값으로 바꾼 것을 다시 덮는다.
/// 한 줄에 하나씩 "[맞춤] …" · "[남김] …"으로 적는다. HB_Chat 데스크톱 앱이 이 두 표시를 찾아 보여 준다.
/// 종료 코드: 0 끝남 / 1 못 했거나 비교 못 한 곳이 있음 (기준을 옮기지 않음) / 2 사용법 오류.
/// </summary>
public static class ConfigFollow
{
    public const string Flag = "--config-follow";

    /// <summary>기준 폴더 안에서 마지막으로 맞춘 때의 원본을 두는 폴더. HB_Chat 데스크톱 앱(RepoUpdate)도 읽는다.</summary>
    public const string Folder = "followed";

    private const string FileName = "appsettings.json";

    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length != 4 || args[0] != Flag || args.Skip(1).Any(string.IsNullOrWhiteSpace))
        {
            error.WriteLine($"사용법: HB.Orchestration.Mcp.dll {Flag} <원본 폴더> <publish 폴더> <기준 폴더>");
            return 2;
        }
        return ConfigSaveLock.Run(() => Follow(args[1], args[2], args[3], output, error), () =>
        {
            error.WriteLine($"[경고] {FileName}: 다른 설정 저장이 끝나지 않아 맞추지 못했습니다");
            return 1;
        });
    }

    private static int Follow(string sourceDir, string liveDir, string baselineDir, TextWriter output, TextWriter error)
    {
        var (sourcePath, livePath, reviewed) = (Path.Combine(sourceDir, FileName), Path.Combine(liveDir, FileName), Path.Combine(baselineDir, FileName));
        var followed = Path.Combine(baselineDir, Folder, FileName);
        try
        {
            var (source, live) = (ConfigDriftReport.Load(sourcePath), ConfigDriftReport.Load(livePath));
            var again = File.Exists(followed);
            var baseline = again ? followed : reviewed;
            var known = File.Exists(baseline);
            var items = ConfigDrift.CompareValues(source, live, known, known ? ConfigDriftReport.Load(baseline) : null, followed: again).ToList();
            if (!again) items.AddRange(ConfigDrift.CompareValues(source, live, hasBaseline: false, null).Where(d => items.All(i => i.Path != d.Path)));
            foreach (var item in items) item.Follow?.Invoke();
            if (items.Any(i => i.Follow is not null)) Write(livePath, live!.ToJsonString(WriteOptions) + Environment.NewLine);

            // Note는 사람이 읽는 설명이라 알리지 않는다
            foreach (var item in items.Where(i => !i.Path.EndsWith(".Note", StringComparison.OrdinalIgnoreCase)))
                output.WriteLine($"{(item.Follow is null ? "[남김]" : "[맞춤]")} {Describe(item)}");
            if (items.Any(i => i.Kind == ConfigDriftKind.NotComparable)) return 1;
            Directory.CreateDirectory(Path.GetDirectoryName(followed)!);
            File.Copy(sourcePath, followed, overwrite: true);
            File.Copy(sourcePath, reviewed, overwrite: true);
            return 0;
        }
        catch (Exception ex) when (ConfigDriftReport.IsReadFailure(ex))
        {
            error.WriteLine($"[경고] {FileName}: 맞추지 못했습니다 — {ex.Message}");
            return 1;
        }
    }

    private static string Describe(ConfigDriftItem item)
    {
        var agent = Regex.Match(item.Path, @"^Orchestration\.Agents\[Name=([^\]]+)\](?:\.(.+))?$");
        var name = !agent.Success ? item.Path : agent.Groups[2].Success ? $"{agent.Groups[1].Value}의 {agent.Groups[2].Value}" : $"에이전트 {agent.Groups[1].Value}";
        return $"{name} ({(item.Kind == ConfigDriftKind.OnlyInSource ? "새로 생김" : item.Detail)})";
    }

    /// <summary>임시 파일에 쓴 뒤 한 번에 바꾼다 — 읽는 쪽이 반만 쓴 파일을 보지 않게.</summary>
    private static void Write(string path, string text)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, text);
        File.Move(temp, path, overwrite: true);
    }
}
