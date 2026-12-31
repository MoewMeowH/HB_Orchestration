namespace HB.Chat;

/// <summary>데스크톱 앱의 답: 받아들여지면 다시 빌드하기 시작할 것이면 Error가 null, 못 하면 그 까닭.</summary>
public sealed record RebuildAnswer(string? Error);

/// <summary>데스크톱 앱이 알리는 결과. Title은 폰 알림에도 쓰고, Text(실패한 까닭)는 지문으로 들어온 화면에만 보인다.</summary>
public sealed record RebuildReport(bool Ok, string Title, string? Text);

public sealed record RebuildResult(bool Ok, string Title, string? Text, DateTimeOffset At);

/// <summary>
/// 폰의 "다시 빌드하고 켜기". 이 서버는 자기를 끄고 빌드할 수 없어, 이 서버를 띄운 데스크톱 앱에 이름 있는 신호를 울리고 답을 기다린다.
/// 답 · 결과는 데스크톱 앱이 /api/rebuild/*로 보낸다. 결과는 새로 켜진 서버가 받아 폰에서 볼 때까지 들고 있는다.
/// </summary>
/// <param name="signal">신호 이름 (Chat:RebuildSignal) — 데스크톱 앱이 이 서버를 띄울 때 준다. 없으면 데스크톱 앱 없이 켠 서버라 단추를 보이지 않는다.</param>
public sealed class AppRebuild(string? signal)
{
    internal const int MaxText = 2000;
    private const string NoAnswer = "PC의 데스크톱 앱이 답하지 않아요. PC에서 확인해 주세요.";

    /// <summary>답을 기다리는 시간 (시험이 줄인다).</summary>
    internal TimeSpan AnswerTime { get; set; } = TimeSpan.FromSeconds(10);

    private readonly Lock _lock = new();
    private TaskCompletionSource<string?>? _asked;

    public bool Available => !string.IsNullOrEmpty(signal);

    /// <summary>아직 폰에서 보지 않은 결과.</summary>
    public RebuildResult? Result { get; private set; }

    /// <summary>이 서버가 켜진 때 — 달라지면 폰 화면이 "다시 빌드하는 중"을 끝낸다.</summary>
    public DateTimeOffset Started { get; } = DateTimeOffset.Now;

    /// <summary>데스크톱 앱에 부탁한다. 시작하지 못한 까닭, 시작했으면 null.</summary>
    public async Task<string?> AskAsync(CancellationToken ct)
    {
        if (!Available) return "데스크톱 앱이 켠 서버에서만 할 수 있어요.";
        var asked = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock)
        {
            if (_asked is not null) return "이미 부탁했어요. 잠시 기다려 주세요.";
            _asked = asked;
        }
        try
        {
            if (!OperatingSystem.IsWindows() || !EventWaitHandle.TryOpenExisting(signal!, out var desktop)) return NoAnswer;
            using (desktop) desktop.Set();
            // 시간이 다 된 것도 답 하나로 — 그 순간 온 답과 하나만 이겨, 폰이 들은 것과 데스크톱 앱이 하는 일이 같다
            using var late = CancellationTokenSource.CreateLinkedTokenSource(ct);
            late.CancelAfter(AnswerTime);
            using var _ = late.Token.Register(() => asked.TrySetResult(NoAnswer));
            if (await asked.Task is { } error) return error;
            Result = null;
            return null;
        }
        finally { lock (_lock) _asked = null; }
    }

    /// <summary>데스크톱 앱의 답. 기다리는 부탁이 없으면(늦었으면) false — 폰에는 이미 안 됐다고 했으니 데스크톱 앱이 시작하지 않는다.</summary>
    public bool Answer(string? error)
    {
        lock (_lock) return _asked?.TrySetResult(error) == true;
    }

    public void Finish(RebuildReport report) => Result = new(report.Ok, report.Title, report.Text, DateTimeOffset.Now);

    /// <summary>폰에서 결과를 봤다.</summary>
    public void Seen() => Result = null;
}
