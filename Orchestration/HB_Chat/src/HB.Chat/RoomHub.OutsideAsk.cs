namespace HB.Chat;

/// <summary>밖에 물어보기 (<see cref="HB.Chat.OutsideAsks"/>): 방 · 작업 폴더 · 모델 확인과 두 AI 띄우기. 방의 실행 상태(Live)는 건드리지 않는다.</summary>
public sealed partial class RoomHub
{
    internal OutsideAsks OutsideAsks { get; }

    private OutsideAsks NewOutsideAsks() => new(((ISideAskRooms)this).InRoom, () => options.Value.DataFolder, new Dictionary<string, OutsideAi>
    {
        [OutsideAsks.Codex] = AskCodexOutsideAsync,
        [OutsideAsks.Gemini] = (call, answer, ct) => Agy!.AskAsync(call, answer, ct),
    }, OutsideReads);

    /// <summary>이 방에서 밖의 AI가 읽을 폴더 — 워크트리 방이면 그 워크트리. 읽기를 켜지 않았으면 null.</summary>
    public string? OutsideReads(string roomId) =>
        store.Get(roomId) is { } room && ReadsOutside(room) && RoomPaths.WhyNotRunnable(options.Value, room, out var folder) is null ? folder : null;

    private bool ReadsOutside(Room room) =>
        CanAskOutside(room) && new OutsideReadSettings(() => options.Value.DataFolder, options.Value.WorkspacePath).Allowed(room.Workspace);

    /// <summary>읽기를 켰는데 그 폴더를 지금 쓸 수 없는 까닭 — 말없이 읽지 않는 물음으로 바꾸지 않고 묻지 않는다.</summary>
    private string? WhyNoOutsideReads(string roomId) =>
        store.Get(roomId) is { } room && ReadsOutside(room) ? RoomPaths.WhyNotRunnable(options.Value, room, out _) : null;

    /// <summary>설정에서 끈 폴더의 방에서 쓰는 답을 멈춘다 — 읽기만 껐으면 읽을 수 있던 답만.</summary>
    public void StopOutsideTurnedOff()
    {
        foreach (var (roomId, ask, ai, reads) in OutsideAsks.Writing())
            if (store.Get(roomId) is { } room && (!CanAskOutside(room) || reads && !ReadsOutside(room))) OutsideAsks.Stop(roomId, ask, ai);
    }

    private Task<OutsideResult> AskCodexOutsideAsync(OutsideCall call, IOutsideAnswer answer, CancellationToken ct)
    {
        var o = options.Value;
        return OutsideCodex.AskAsync(call, answer, Path.Combine(o.DataFolder, "outside-codex"), o.CodexHomeDir(),
            CodexAppServerFactory ?? ((args, cwd, env) => CodexAppServerProcess.Start(o.ResolveCodex()!, args, cwd, env)), ct);
    }

    /// <summary>이 방의 작업 폴더에서 밖에 물을 수 있게 켰는지.</summary>
    public bool CanAskOutside(Room room) => new OutsideAskSettings(() => options.Value.DataFolder, options.Value.WorkspacePath).Allowed(room.Workspace);

    public string? WhyNoOutsideCodex(string roomId) =>
        WhyNoOutsideReads(roomId) ?? (CodexAppServerFactory is null && options.Value.ResolveCodex() is null ? "Codex CLI를 찾지 못했어요. 설정 → 연결 → 경로에서 고르세요." : null);

    public string? WhyNoOutsideGemini(string roomId) =>
        WhyNoOutsideReads(roomId) ?? (Agy is { } agy ? agy.WhyNotAsk(reads: OutsideReads(roomId) is not null) : "agy가 없어요.");

    /// <summary>이 방에서 Gemini에 못 묻는 까닭이 카나리를 돌리면 풀리는 것인지.</summary>
    public bool NeedsCanary(string roomId) => WhyNoOutsideReads(roomId) is null && Agy?.NeedsCanary(OutsideReads(roomId) is not null) == true;

    /// <summary>밖에 묻는다. 오류 문구, 받으면 null.</summary>
    /// <param name="codex">물을 Codex 모델 (비면 Codex 기본). null이면 Codex에는 묻지 않는다.</param>
    /// <param name="gemini">물을 Gemini 모델. null이면 Gemini에는 묻지 않는다.</param>
    public string? AskOutside(string roomId, string? question, IReadOnlyList<OutsideQuote> quotes, string? codex, string? effort, string? gemini, bool fresh)
    {
        question = question?.Trim() ?? "";
        if (WhyNotOutside(roomId) is { } closed) return closed;
        if (quotes.Count > OutsideAsks.MaxQuotes) return $"옮길 글은 {OutsideAsks.MaxQuotes}개까지예요.";
        if (question.Length == 0 && quotes.Count == 0) return "물을 말을 적어 주세요.";
        var length = OutsideAsks.Compose(question, quotes).Length;
        if (length > OutsideAsks.MaxChars) return $"보낼 글이 너무 길어요 ({length:N0}자). 옮긴 글과 물음을 더해 {OutsideAsks.MaxChars:N0}자까지예요.";
        var picks = new List<OutsidePick>();
        if (codex is not null)
        {
            var models = CodexModels.Available();
            if ((WhyNoOutsideCodex(roomId) ?? CodexModels.Check(codex, effort, models)) is { } why) return why;
            picks.Add(new(OutsideAsks.Codex, codex, codex.Length == 0 ? "Codex 기본" : models.First(m => m.Slug == codex).Name, effort));
        }
        if (gemini is not null)
        {
            if (WhyNoOutsideGemini(roomId) is { } why) return why;
            if (!ClaudeArgs.IsSafeName(gemini) || !gemini.StartsWith("gemini-", StringComparison.Ordinal)) return $"Gemini 모델 '{gemini}'은 쓸 수 없어요.";
            picks.Add(new(OutsideAsks.Gemini, gemini, Agy!.AskModelName(gemini), null));
        }
        if (picks.Count == 0) return "물어볼 AI를 고르세요.";
        return StartOutside(roomId, () => OutsideAsks.Start(roomId, question, quotes, picks, fresh));
    }

    /// <summary>답하지 못한 답을 다시 묻는다.</summary>
    public string? AskOutsideAgain(string roomId, string? ask, string? ai) =>
        WhyNotOutside(roomId) ?? (ai == OutsideAsks.Gemini ? WhyNoOutsideGemini(roomId) : WhyNoOutsideCodex(roomId)) ?? StartOutside(roomId, () => OutsideAsks.Again(roomId, ask, ai));

    private string? WhyNotOutside(string roomId) =>
        store.Get(roomId) is not { } room ? "없는 방이에요."
        : room.DeletedAt is not null ? "휴지통에 있는 방이에요."
        : !CanAskOutside(room) ? $"작업 폴더 '{room.Workspace}'에서는 밖에 물어보기를 켜지 않았어요. PC의 설정 → 연결에서 켜세요."
        : null;

    private string? StartOutside(string roomId, Func<string?> start)
    {
        string? error;
        lock (_startGate) error = _startsHeld ? StartsHeldError : start();
        if (error is not null || store.Get(roomId) is { DeletedAt: null }) return error;
        OutsideAsks.StopAll(roomId); // 위에서 방을 본 뒤 지워졌다 — 지우는 쪽은 저장한 뒤에 멈추니 둘 가운데 하나는 본다
        return "휴지통에 있는 방이에요.";
    }
}
