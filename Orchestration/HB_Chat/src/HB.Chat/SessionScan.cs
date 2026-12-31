using System.Collections.Concurrent;
using HB.Orchestration.Records;
using HB.Orchestration.Shared;
using SessionFile = HB.Orchestration.Records.ClaudeSessionsService.SessionFile;

namespace HB.Chat;

/// <summary>
/// Claude 세션 기록을 "기록" 화면이 처음 찾을 때 뒤에서 한 파일씩 읽는다 — 수백 개(1GB 남짓)라 앱을 켤 때 읽지 않고, 화면은 읽은 만큼 먼저 보인다.
/// 세션 기록을 읽는 일은 모두 이 클래스의 한 줄(<see cref="_turn"/>)을 선다. 한꺼번에 여럿을 읽으면 다른 요청이 늦어진다.
/// </summary>
public sealed class SessionScan(ClaudeSessionsService sessions, IHostApplicationLifetime life, ILogger<SessionScan> logger)
{
    /// <summary>제목과 대화의 말 수. 본문을 다 읽어야 알 수 있다.</summary>
    public sealed record Label(string Title, int Messages);

    /// <summary>지금까지 읽은 것.</summary>
    /// <param name="Files">모든 기록 파일, 최근 수정 순.</param>
    /// <param name="Read">읽은 요약, 같은 차례. 파일이 그 뒤로 자랐으면 앞서 읽은 것이다.</param>
    /// <param name="Links">세션에 이어진 실행. 아직 안 읽은 기록이 있으면 확정된 것만 잇는다 — 그 기록이 같은 실행을 확정할 수 있다.</param>
    /// <param name="Unread">한 번도 읽지 않은 파일 수.</param>
    public sealed record Look(string? Error, IReadOnlyList<SessionFile> Files, IReadOnlyDictionary<string, TranscriptSummary> Read,
        IReadOnlyDictionary<TranscriptSummary, List<RunLink>> Links, int Unread)
    {
        public TranscriptSummary? Of(SessionFile file) => Read.GetValueOrDefault(file.Path);
    }

    /// <summary>열어 둔 대화의 본문 수 — 큰 기록은 하나가 수십 MB다.</summary>
    private const int Bodies = 2;

    /// <summary>자라는 기록을 다시 읽는 간격. 처음부터 다시 읽으므로 지금 쓰는 큰 세션을 화면이 물을 때마다 읽지 않게.</summary>
    internal TimeSpan Again { get; set; } = TimeSpan.FromSeconds(30);

    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly ChatTranscriptCache _bodies = new(() => Bodies);
    private readonly ConcurrentDictionary<string, (SessionFile File, Label Label)> _labels = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>요약 · 제목을 마지막으로 읽은 때.</summary>
    private readonly ConcurrentDictionary<(string Path, bool Label), long> _readAt = new();

    private readonly Lock _gate = new();
    private IReadOnlyList<SessionFile> _first = [], _all = [];
    private Task? _work;

    public Look See(IReadOnlyList<CallRecord> calls)
    {
        var (all, error) = sessions.Files();
        var files = all.DistinctBy(f => f.SessionId, StringComparer.OrdinalIgnoreCase).ToList(); // 같은 세션이 두 폴더에 있으면 (폴더를 옮긴 세션) 최근 것
        var read = new Dictionary<string, TranscriptSummary>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
            if (sessions.Known(file) is { } known) read[file.Path] = known.Summary;
        var links = RunLinker.LinkAll([.. read.Values], calls);
        var unread = files.Count - read.Count;
        if (unread > 0)
            foreach (var list in links.Values)
                for (var i = 0; i < list.Count; i++)
                    if (list[i].Kind != RunLinkKind.Confirmed) list[i] = new(list[i].Call, RunLinkKind.None, null, 0);
        return new(error, files, read, links, unread);
    }

    /// <summary>제목과 말 수. 아직 읽지 않았으면 null.</summary>
    public Label? LabelOf(SessionFile file) => _labels.TryGetValue(file.Path, out var had) ? had.Label : null;

    /// <summary>읽지 않았거나, 읽은 뒤로 자라 다시 읽을 때가 된 파일 수.</summary>
    public int Waiting(Look look) => look.Files.Count(NeedsSummary);

    /// <summary>나머지를 뒤에서 읽기 시작한다. first는 먼저 읽을 것 — 이것만 제목 · 말 수까지 센다.</summary>
    public void ReadRest(Look look, IReadOnlyList<SessionFile> first)
    {
        lock (_gate)
        {
            (_first, _all) = (first, look.Files);
            _work ??= Task.Run(WorkAsync);
        }
    }

    /// <summary>이 파일 하나를 바로 읽는다.</summary>
    public async Task<TranscriptSummary> ReadAsync(SessionFile file, CancellationToken ct)
    {
        if (sessions.Known(file) is { } known && (known.Fresh || !Due(file, label: false))) return known.Summary;
        return await InTurnAsync(() => ReadSummary(file), ct);
    }

    /// <summary>대화 본문. 자란 기록은 붙은 줄만 더 읽는다.</summary>
    public Task<ChatTranscript> ChatAsync(SessionFile file, TranscriptSummary session, CancellationToken ct) => InTurnAsync(() =>
    {
        var chat = _bodies.Get(session);
        if (chat.FormatError is null) _labels[file.Path] = (new(file.Path, session.FileBytes, session.LastWriteUtc), LabelOf(chat)); // 요약이 옛것이면 본문도 그때 것이다
        return chat;
    }, ct);

    /// <summary>세션 기록을 읽는 다른 일(서브에이전트 결과 보관 · 방 컨텍스트)도 이 줄을 선다.</summary>
    public async Task<T> InTurnAsync<T>(Func<T> read, CancellationToken ct)
    {
        await _turn.WaitAsync(ct);
        try { return read(); }
        finally { _turn.Release(); }
    }

    private static Label LabelOf(ChatTranscript chat) => new(ChatRoomBuilder.TitleOf(chat), chat.Entries.Count);

    private async Task WorkAsync()
    {
        try
        {
            while (Next() is var (file, label))
            {
                await InTurnAsync(() => label ? ReadLabel(file) : (object)ReadSummary(file), life.ApplicationStopping);
            }
        }
        catch (Exception ex)
        {
            if (ex is not OperationCanceledException) logger.LogError(ex, "세션 기록을 읽다 멈춤");
            lock (_gate) _work = null; // 화면이 다시 물으면 이어 읽는다
        }
    }

    /// <summary>다음에 읽을 것: 보고 있는 쪽의 요약 → 그 제목 · 말 수 → 나머지 요약. 없으면 일을 마친다.</summary>
    private (SessionFile File, bool Label)? Next()
    {
        lock (_gate)
        {
            if (_first.FirstOrDefault(NeedsSummary) is { } summary) return (summary, false);
            if (_first.FirstOrDefault(NeedsLabel) is { } label) return (label, true);
            if (_all.FirstOrDefault(NeedsSummary) is { } rest) return (rest, false);
            _work = null;
            return null;
        }
    }

    private bool NeedsSummary(SessionFile file) => sessions.Known(file) is not { } known || (!known.Fresh && Due(file, label: false));
    private bool NeedsLabel(SessionFile file) => !_labels.TryGetValue(file.Path, out var had) || (had.File != file && had.File.WriteUtc <= file.WriteUtc && Due(file, label: true));
    private bool Due(SessionFile file, bool label) => !_readAt.TryGetValue((file.Path, label), out var at) || Environment.TickCount64 - at >= Again.TotalMilliseconds;

    /// <summary>제목만 남기고 본문은 버린다. 읽지 못했으면(까닭은 요약에 있다) 나중에 다시 읽게 옛 파일로 적는다.</summary>
    private Label ReadLabel(SessionFile file)
    {
        var chat = ClaudeChatReader.Read(file.Path);
        var label = LabelOf(chat);
        _labels[file.Path] = (chat.FormatError is null ? file : file with { WriteUtc = default }, label);
        _readAt[(file.Path, true)] = Environment.TickCount64;
        return label;
    }

    private TranscriptSummary ReadSummary(SessionFile file)
    {
        var summary = sessions.ReadOne(file);
        _readAt[(file.Path, false)] = Environment.TickCount64;
        return summary;
    }
}
